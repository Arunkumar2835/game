package com.rummy.game;

import com.fasterxml.jackson.core.JsonProcessingException;
import com.fasterxml.jackson.core.type.TypeReference;
import com.fasterxml.jackson.databind.ObjectMapper;
import com.rummy.engine.Card;
import com.rummy.engine.DeckService;
import com.rummy.engine.MeldValidator;
import com.rummy.game.GameRoomState.Phase;
import com.rummy.game.GameRoomState.PlayerHand;
import com.rummy.game.GameRoomState.Seat;
import com.rummy.game.GameRoomState.SeatStatus;
import com.rummy.game.WsEvents.*;
import com.socialrummy.economy.CoinLedgerService;
import lombok.RequiredArgsConstructor;
import lombok.extern.slf4j.Slf4j;
import org.springframework.context.event.EventListener;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.data.redis.core.script.DefaultRedisScript;
import org.springframework.messaging.handler.annotation.MessageMapping;
import org.springframework.messaging.handler.annotation.Payload;
import org.springframework.messaging.simp.SimpMessagingTemplate;
import org.springframework.scheduling.annotation.Scheduled;
import org.springframework.stereotype.Controller;
import org.springframework.stereotype.Service;
import org.springframework.web.socket.messaging.SessionDisconnectEvent;

import java.security.Principal;
import java.security.SecureRandom;
import java.time.Duration;
import java.util.*;
import java.util.function.Supplier;

// Requires @EnableScheduling. STOMP principal name = numeric user id.
@Slf4j
@Service
@RequiredArgsConstructor
public class GameRoomService {

    static final long TURN_MS = 30_000;
    static final long DISCONNECT_GRACE_MS = 5_000;
    static final long FILL_WAIT_MS = 20_000;
    static final int FIRST_DROP = 20;
    static final int MIDDLE_DROP = 40;
    static final int MAX_MISSED_TURNS = 3;
    static final Duration ROOM_TTL = Duration.ofHours(2);
    static final Duration FINISHED_TTL = Duration.ofMinutes(10);
    static final Duration LOCK_LEASE = Duration.ofSeconds(5);

    static final String ROOM = "rummy:room:";
    static final String LOCK = "rummy:lock:";
    static final String BUCKET = "rummy:mm:";
    static final String USER = "rummy:user:";
    static final String DEADLINES = "rummy:deadlines";
    static final String F_STATE = "state", F_DECK = "deck", F_HAND = "hand:";

    private static final DefaultRedisScript<Long> CAS_DEL = new DefaultRedisScript<>(
            "if redis.call('get',KEYS[1])==ARGV[1] then return redis.call('del',KEYS[1]) else return 0 end", Long.class);
    private static final TypeReference<List<String>> STR_LIST = new TypeReference<>() {};

    private final StringRedisTemplate redis;
    private final ObjectMapper json;
    private final SimpMessagingTemplate ws;
    private final CoinLedgerService ledger;
    private final DeckService decks = new DeckService();
    private final MeldValidator validator = new MeldValidator();
    private final SecureRandom random = new SecureRandom();

    // ---------------------------------------------------------------- entry points

    public void handle(long uid, ClientAction a) {
        try {
            if (a == null || a.t() == null) throw new GameException("BAD_ACTION", "missing type");
            if (a.t() == ClientType.JOIN_TABLE) {
                join(uid, a);
                return;
            }
            String roomId = redis.opsForValue().get(USER + uid);
            if (roomId == null) throw new GameException("NO_TABLE", "not seated");
            lockedDo(roomId, () -> act(load(roomId), uid, a));
        } catch (GameException e) {
            toUser(uid, new Err(e.code, e.getMessage()));
        } catch (CoinLedgerService.InsufficientCoinsException e) {
            toUser(uid, new Err("INSUFFICIENT_COINS", e.getMessage()));
        } catch (IllegalArgumentException e) {
            toUser(uid, new Err("BAD_ACTION", e.getMessage()));
        }
    }

    public void disconnected(long uid) {
        String roomId = redis.opsForValue().get(USER + uid);
        if (roomId == null) return;
        lockedDo(roomId, () -> {
            Room r = loadOrNull(roomId);
            if (r == null) return;
            r.s.seatOf(uid).ifPresent(p -> {
                p.setConnected(false);
                if (inPlay(r.s) && r.s.current() == p) {
                    long deadline = Math.min(r.s.getTurnDeadline(), now() + DISCONNECT_GRACE_MS);
                    r.s.setTurnDeadline(deadline);
                    redis.opsForZSet().add(DEADLINES, roomId, deadline);
                }
                save(r);
                broadcast(r, turnUpdate(r));
            });
        });
    }

    @Scheduled(fixedDelay = 250)
    public void sweepDeadlines() {
        long now = now();
        Set<String> due = redis.opsForZSet().rangeByScore(DEADLINES, 0, now);
        if (due == null) return;
        for (String roomId : due) {
            try {
                tryLockedDo(roomId, () -> onDeadline(roomId, now));
            } catch (RuntimeException e) {
                log.error("deadline failed room={}", roomId, e);
            }
        }
    }

    // ---------------------------------------------------------------- matchmaking

    private void join(long uid, ClientAction a) {
        String existing = redis.opsForValue().get(USER + uid);
        if (existing != null && locked(existing, () -> reconnect(existing, uid))) return;

        int seats = a.seats() == null ? 6 : a.seats();
        if (seats != 2 && seats != 6) throw new GameException("BAD_SEATS", "seats must be 2 or 6");
        if (a.buyIn() == null || a.buyIn() <= 0) throw new GameException("BAD_BUY_IN", "buyIn required");
        long buyIn = a.buyIn();
        String bucket = BUCKET + seats + ":" + buyIn;

        // Lock order: bucket -> room.
        lockedDo(bucket, () -> {
            String current = redis.opsForValue().get(bucket);
            Room existingRoom = current == null ? null : locked(current, () -> loadOrNull(current));
            String roomId = current;
            if (existingRoom == null || existingRoom.s.getPhase() != Phase.WAITING || existingRoom.s.full()) {
                roomId = UUID.randomUUID().toString();
                redis.opsForValue().set(bucket, roomId, ROOM_TTL);
            }
            String id = roomId;
            lockedDo(id, () -> seatPlayer(id, bucket, uid, seats, buyIn));
        });
    }

    private void seatPlayer(String roomId, String bucket, long uid, int seats, long buyIn) {
        Room r = loadOrNull(roomId);
        if (r == null) r = newRoom(roomId, seats, buyIn);
        GameRoomState s = r.s;
        if (s.seatOf(uid).isEmpty()) {
            ledger.buyIn(uid, roomId, buyIn);
            s.getPlayers().add(Seat.builder().seat(s.getPlayers().size()).userId(uid).build());
            redis.opsForValue().set(USER + uid, roomId, ROOM_TTL);
        }
        if (s.full()) {
            redis.execute(CAS_DEL, List.of(bucket), roomId);
            startDeal(r);
        } else if (s.getPlayers().size() >= 2 && s.getWaitDeadline() == 0) {
            // 6-seat tables start with >= 2 players once the fill window closes.
            s.setWaitDeadline(now() + FILL_WAIT_MS);
            redis.opsForZSet().add(DEADLINES, roomId, s.getWaitDeadline());
        }
        save(r);
        if (s.getPhase() == Phase.WAITING) toUser(uid, roomJoined(r, uid));
        broadcast(r, turnUpdate(r));
    }

    private boolean reconnect(String roomId, long uid) {
        Room r = loadOrNull(roomId);
        Optional<Seat> seat = r == null ? Optional.empty() : r.s.seatOf(uid);
        if (seat.isEmpty() || r.s.getPhase() == Phase.FINISHED || seat.get().getStatus() != SeatStatus.ACTIVE) {
            redis.execute(CAS_DEL, List.of(USER + uid), roomId);
            return false;
        }
        Seat p = seat.get();
        p.setConnected(true);
        p.setMissedTurns(0);
        save(r);
        toUser(uid, r.s.getPhase() == Phase.WAITING ? roomJoined(r, uid) : dealHand(r, p));
        broadcast(r, turnUpdate(r));
        return true;
    }

    private Room newRoom(String roomId, int seats, long buyIn) {
        Room r = new Room();
        r.s = GameRoomState.builder()
                .roomId(roomId).seats(seats).buyIn(buyIn).phase(Phase.WAITING).createdAt(now()).build();
        return r;
    }

    // ---------------------------------------------------------------- dealing & turns

    private void startDeal(Room r) {
        GameRoomState s = r.s;
        s.setSeats(s.getPlayers().size());
        DeckService.Shoe shoe = decks.newShuffledShoe();
        r.deck = new ArrayList<>(shoe.cards().stream().map(CardCodec::encode).toList());
        for (Seat p : s.getPlayers()) {
            List<String> cards = new ArrayList<>(r.deck.subList(0, MeldValidator.HAND_SIZE));
            r.deck.subList(0, MeldValidator.HAND_SIZE).clear();
            r.hands.put(p.getUserId(), new PlayerHand(cards, null));
            r.dirtyHands.add(p.getUserId());
            p.setHandCount(cards.size());
        }
        s.getDiscardPile().add(r.deck.remove(0));
        s.setDeckCount(r.deck.size());
        r.deckDirty = true;
        s.setWildCard(CardCodec.encode(shoe.wildJokerCard()));
        s.setWildRank(shoe.wildJokerRank().name());
        s.setWaitDeadline(0);
        for (Seat p : s.getPlayers()) toUser(p.getUserId(), dealHand(r, p));
        beginTurn(r, random.nextInt(s.getPlayers().size()));
    }

    private void beginTurn(Room r, int seatIdx) {
        GameRoomState s = r.s;
        s.setCurrentSeat(seatIdx);
        s.setPhase(Phase.AWAIT_DRAW);
        s.setTurnSeq(s.getTurnSeq() + 1);
        s.setLastDrawn(null);
        s.setDrewFromDiscard(false);
        long deadline = now() + (s.current().isConnected() ? TURN_MS : DISCONNECT_GRACE_MS);
        s.setTurnDeadline(deadline);
        redis.opsForZSet().add(DEADLINES, s.getRoomId(), deadline);
        broadcast(r, turnUpdate(r));
    }

    private void nextTurn(Room r) {
        GameRoomState s = r.s;
        List<Seat> active = s.active();
        if (active.size() == 1) {
            endRound(r, active.get(0));
            return;
        }
        int n = s.getPlayers().size();
        for (int i = 1; i <= n; i++) {
            int idx = (s.getCurrentSeat() + i) % n;
            if (s.getPlayers().get(idx).getStatus() == SeatStatus.ACTIVE) {
                beginTurn(r, idx);
                return;
            }
        }
    }

    private void onDeadline(String roomId, long now) {
        Room r = loadOrNull(roomId);
        if (r == null || r.s.getPhase() == Phase.FINISHED) {
            redis.opsForZSet().remove(DEADLINES, roomId);
            return;
        }
        GameRoomState s = r.s;
        if (s.getPhase() == Phase.WAITING) {
            if (s.getWaitDeadline() == 0 || s.getPlayers().size() < 2) {
                redis.opsForZSet().remove(DEADLINES, roomId);
                return;
            }
            if (s.getWaitDeadline() > now) return;
            redis.execute(CAS_DEL, List.of(BUCKET + s.getSeats() + ":" + s.getBuyIn()), roomId);
            startDeal(r);
        } else {
            if (s.getTurnDeadline() > now) {
                redis.opsForZSet().add(DEADLINES, roomId, s.getTurnDeadline());
                return;
            }
            autoPlay(r);
        }
        save(r);
    }

    // ---------------------------------------------------------------- player actions

    private void act(Room r, long uid, ClientAction a) {
        GameRoomState s = r.s;
        if (!inPlay(s)) throw new GameException("NOT_IN_PLAY", "round not in play");
        Seat p = s.seatOf(uid).orElseThrow(() -> new GameException("NO_TABLE", "not seated"));
        if (p.getStatus() != SeatStatus.ACTIVE) throw new GameException("OUT", "no longer in round");
        if (s.current() != p) throw new GameException("NOT_YOUR_TURN", "not your turn");
        PlayerHand hand = r.hand(uid);

        switch (a.t()) {
            case DRAW_DECK -> {
                requirePhase(s, Phase.AWAIT_DRAW);
                draw(r, p, hand, drawFromDeck(r), false, false);
            }
            case DRAW_DISCARD -> {
                requirePhase(s, Phase.AWAIT_DRAW);
                String top = s.top();
                if (top == null) throw new GameException("EMPTY_DISCARD", "discard pile empty");
                // Jokers (printed or wild rank) cannot be picked from the open pile.
                if (CardCodec.decode(top).isJoker(wildRank(s)))
                    throw new GameException("JOKER_PICK", "cannot pick a joker from discard");
                s.getDiscardPile().remove(s.getDiscardPile().size() - 1);
                draw(r, p, hand, top, true, false);
            }
            case DISCARD -> {
                requirePhase(s, Phase.AWAIT_DISCARD);
                String card = requireInHand(hand, a.card());
                if (s.isDrewFromDiscard() && card.equals(s.getLastDrawn()))
                    throw new GameException("SAME_CARD", "cannot discard the card just picked from discard");
                p.setMissedTurns(0);
                discard(r, p, hand, card, false);
                hand.setLayout(validLayout(a.groups(), hand.getCards()) ? a.groups() : null);
                nextTurn(r);
            }
            case DROP -> {
                requirePhase(s, Phase.AWAIT_DRAW);
                drop(r, p, false);
            }
            case DECLARE -> {
                requirePhase(s, Phase.AWAIT_DISCARD);
                declare(r, p, hand, a);
            }
            default -> throw new GameException("BAD_ACTION", "unsupported");
        }
        save(r);
    }

    private void draw(Room r, Seat p, PlayerHand hand, String card, boolean fromDiscard, boolean auto) {
        GameRoomState s = r.s;
        hand.getCards().add(card);
        r.dirtyHands.add(p.getUserId());
        p.setHandCount(hand.getCards().size());
        p.setHasDrawn(true);
        s.setLastDrawn(card);
        s.setDrewFromDiscard(fromDiscard);
        s.setPhase(Phase.AWAIT_DISCARD);
        ClientType type = fromDiscard ? ClientType.DRAW_DISCARD : ClientType.DRAW_DECK;
        Boolean autoFlag = auto ? Boolean.TRUE : null;
        broadcast(r, new PlayerAction(s.getRoomId(), s.getTurnSeq(), p.getUserId(), type,
                fromDiscard ? card : null, null, autoFlag));
        if (!fromDiscard)
            toUser(p.getUserId(), new PlayerAction(s.getRoomId(), s.getTurnSeq(), p.getUserId(), type, card, null, autoFlag));
    }

    private void discard(Room r, Seat p, PlayerHand hand, String card, boolean auto) {
        hand.getCards().remove(card);
        r.dirtyHands.add(p.getUserId());
        p.setHandCount(hand.getCards().size());
        r.s.getDiscardPile().add(card);
        broadcast(r, new PlayerAction(r.s.getRoomId(), r.s.getTurnSeq(), p.getUserId(), ClientType.DISCARD,
                card, null, auto ? Boolean.TRUE : null));
    }

    private void drop(Room r, Seat p, boolean auto) {
        // First drop = before the player's first draw of the deal; any later drop is a middle drop.
        int pts = p.isHasDrawn() ? MIDDLE_DROP : FIRST_DROP;
        p.setStatus(SeatStatus.DROPPED);
        p.setPoints(pts);
        broadcast(r, new PlayerAction(r.s.getRoomId(), r.s.getTurnSeq(), p.getUserId(), ClientType.DROP,
                null, pts, auto ? Boolean.TRUE : null));
        nextTurn(r);
    }

    private void declare(Room r, Seat p, PlayerHand hand, ClientAction a) {
        GameRoomState s = r.s;
        String finish = requireInHand(hand, a.card());
        List<String> rest = new ArrayList<>(hand.getCards());
        rest.remove(finish);
        if (!validLayout(a.groups(), rest)) throw new GameException("BAD_GROUPS", "groups must cover your 13 cards");

        List<List<Card>> groups = a.groups().stream().map(CardCodec::decode).toList();
        MeldValidator.DeclareResult res = validator.declare(groups, wildRank(s));
        hand.setCards(rest);
        hand.setLayout(a.groups());
        r.dirtyHands.add(p.getUserId());
        p.setHandCount(rest.size());
        s.getDiscardPile().add(finish);

        if (res.valid()) {
            broadcast(r, new PlayerAction(s.getRoomId(), s.getTurnSeq(), p.getUserId(), ClientType.DECLARE, finish, 0, null));
            endRound(r, p);
        } else {
            // Wrong show: full 80 and out; round continues if 2+ players remain.
            p.setStatus(SeatStatus.WRONG_SHOW);
            p.setPoints(res.points());
            broadcast(r, new PlayerAction(s.getRoomId(), s.getTurnSeq(), p.getUserId(), ClientType.DECLARE,
                    finish, res.points(), null));
            nextTurn(r);
        }
    }

    private void autoPlay(Room r) {
        GameRoomState s = r.s;
        Seat p = s.current();
        PlayerHand hand = r.hand(p.getUserId());
        p.setMissedTurns(p.getMissedTurns() + 1);
        if (p.getMissedTurns() >= MAX_MISSED_TURNS) {
            drop(r, p, true);
            return;
        }
        if (s.getPhase() == Phase.AWAIT_DRAW) draw(r, p, hand, drawFromDeck(r), false, true);

        String card;
        if (!s.isDrewFromDiscard()) {
            // Throwing back the drawn card keeps the player's saved layout valid.
            card = s.getLastDrawn();
        } else {
            Card.Rank wild = wildRank(s);
            card = hand.getCards().stream()
                    .filter(c -> !c.equals(s.getLastDrawn()))
                    .filter(c -> !CardCodec.decode(c).isJoker(wild))
                    .max(Comparator.comparingInt(c -> CardCodec.decode(c).penaltyPoints(wild)))
                    .orElse(hand.getCards().get(0));
            hand.setLayout(null);
        }
        discard(r, p, hand, card, true);
        nextTurn(r);
    }

    private String drawFromDeck(Room r) {
        GameRoomState s = r.s;
        if (r.deck.isEmpty()) {
            // Reshuffle open pile (except its top) into a new closed deck.
            List<String> pile = s.getDiscardPile();
            String top = pile.remove(pile.size() - 1);
            Collections.shuffle(pile, random);
            r.deck.addAll(pile);
            pile.clear();
            pile.add(top);
            if (r.deck.isEmpty()) throw new GameException("DECK_EMPTY", "no cards left");
        }
        String card = r.deck.remove(0);
        s.setDeckCount(r.deck.size());
        r.deckDirty = true;
        return card;
    }

    // ---------------------------------------------------------------- round end

    private void endRound(Room r, Seat winner) {
        GameRoomState s = r.s;
        s.setPhase(Phase.FINISHED);
        s.setWinnerId(winner.getUserId());
        winner.setStatus(SeatStatus.WON);
        winner.setPoints(0);
        redis.opsForZSet().remove(DEADLINES, s.getRoomId());

        Card.Rank wild = wildRank(s);
        List<Score> scores = new ArrayList<>();
        for (Seat p : s.getPlayers()) {
            PlayerHand hand = r.hand(p.getUserId());
            if (p.getStatus() == SeatStatus.ACTIVE) p.setPoints(loserPoints(hand, wild));
            // Dropped hands stay hidden; everyone else is shown.
            List<List<String>> shown = p.getStatus() == SeatStatus.DROPPED ? null
                    : hand.getLayout() != null ? hand.getLayout() : List.of(hand.getCards());
            scores.add(new Score(p.getUserId(), p.getSeat(), p.getStatus().name(), p.getPoints(), shown));
        }

        Long payout = null;
        try {
            payout = ledger.settlePot(s.getRoomId(), winner.getUserId(), s.getPlayers().size()).getAmount();
        } catch (RuntimeException e) {
            log.error("settlePot failed room={} winner={}", s.getRoomId(), winner.getUserId(), e);
        }
        broadcast(r, new RoundResult(s.getRoomId(), winner.getUserId(), s.getWildCard(), payout, scores));
        for (Seat p : s.getPlayers()) redis.execute(CAS_DEL, List.of(USER + p.getUserId()), s.getRoomId());
    }

    private int loserPoints(PlayerHand hand, Card.Rank wild) {
        List<List<Card>> groups = validLayout(hand.getLayout(), hand.getCards())
                ? hand.getLayout().stream().map(CardCodec::decode).toList()
                : hand.getCards().stream().map(c -> List.of(CardCodec.decode(c))).toList();
        return validator.evaluate(groups, wild).points();
    }

    // ---------------------------------------------------------------- views

    private DealHand dealHand(Room r, Seat p) {
        GameRoomState s = r.s;
        return new DealHand(s.getRoomId(), p.getSeat(), List.copyOf(r.hand(p.getUserId()).getCards()),
                s.getWildCard(), s.getWildRank(), s.top(), seatViews(s));
    }

    private RoomJoined roomJoined(Room r, long uid) {
        GameRoomState s = r.s;
        int seat = s.seatOf(uid).map(Seat::getSeat).orElse(-1);
        Long deadline = s.getWaitDeadline() > 0 ? s.getWaitDeadline() : null;
        return new RoomJoined(s.getRoomId(), seat, s.getSeats(), s.getBuyIn(), s.getPhase().name(), deadline, seatViews(s));
    }

    private TurnUpdate turnUpdate(Room r) {
        GameRoomState s = r.s;
        boolean play = inPlay(s);
        return new TurnUpdate(s.getRoomId(), s.getTurnSeq(), s.getPhase().name(),
                play ? s.getCurrentSeat() : null,
                play ? s.current().getUserId() : null,
                play ? Long.valueOf(s.getTurnDeadline()) : (s.getWaitDeadline() > 0 ? Long.valueOf(s.getWaitDeadline()) : null),
                s.top(), play ? s.getDeckCount() : null, s.getWildCard(), seatViews(s));
    }

    private static List<SeatView> seatViews(GameRoomState s) {
        return s.getPlayers().stream()
                .map(p -> new SeatView(p.getSeat(), p.getUserId(), p.getStatus().name(), p.isConnected(), p.getHandCount()))
                .toList();
    }

    private void broadcast(Room r, ServerEvent e) {
        ws.convertAndSend(WsEvents.TABLE_TOPIC + r.s.getRoomId(), e);
    }

    private void toUser(long uid, ServerEvent e) {
        ws.convertAndSendToUser(String.valueOf(uid), WsEvents.USER_QUEUE, e);
    }

    // ---------------------------------------------------------------- validation helpers

    private static boolean inPlay(GameRoomState s) {
        return s.getPhase() == Phase.AWAIT_DRAW || s.getPhase() == Phase.AWAIT_DISCARD;
    }

    private static void requirePhase(GameRoomState s, Phase phase) {
        if (s.getPhase() != phase) throw new GameException("BAD_PHASE", "expected " + phase);
    }

    private static String requireInHand(PlayerHand hand, String card) {
        if (card == null || !hand.getCards().contains(card)) throw new GameException("NOT_IN_HAND", "card not in hand");
        return card;
    }

    private static boolean validLayout(List<List<String>> groups, List<String> cards) {
        if (groups == null || groups.isEmpty()) return false;
        List<String> flat = groups.stream().flatMap(List::stream).sorted().toList();
        return flat.equals(cards.stream().sorted().toList());
    }

    private static Card.Rank wildRank(GameRoomState s) {
        return Card.Rank.valueOf(s.getWildRank());
    }

    private static long now() {
        return System.currentTimeMillis();
    }

    // ---------------------------------------------------------------- redis persistence

    private Room load(String roomId) {
        Room r = loadOrNull(roomId);
        if (r == null) throw new GameException("NO_TABLE", "table not found");
        return r;
    }

    private Room loadOrNull(String roomId) {
        Map<Object, Object> h = redis.opsForHash().entries(ROOM + roomId);
        if (h.isEmpty() || !h.containsKey(F_STATE)) return null;
        try {
            Room r = new Room();
            r.s = json.readValue((String) h.get(F_STATE), GameRoomState.class);
            Object deck = h.get(F_DECK);
            r.deck = deck == null ? new ArrayList<>() : new ArrayList<>(json.readValue((String) deck, STR_LIST));
            for (Map.Entry<Object, Object> e : h.entrySet()) {
                String k = (String) e.getKey();
                if (k.startsWith(F_HAND))
                    r.hands.put(Long.parseLong(k.substring(F_HAND.length())), json.readValue((String) e.getValue(), PlayerHand.class));
            }
            return r;
        } catch (JsonProcessingException e) {
            throw new IllegalStateException("corrupt room " + roomId, e);
        }
    }

    private void save(Room r) {
        String key = ROOM + r.s.getRoomId();
        try {
            Map<String, String> fields = new HashMap<>();
            fields.put(F_STATE, json.writeValueAsString(r.s));
            if (r.deckDirty) fields.put(F_DECK, json.writeValueAsString(r.deck));
            for (Long uid : r.dirtyHands) fields.put(F_HAND + uid, json.writeValueAsString(r.hands.get(uid)));
            redis.opsForHash().putAll(key, fields);
            redis.expire(key, r.s.getPhase() == Phase.FINISHED ? FINISHED_TTL : ROOM_TTL);
            r.dirtyHands.clear();
            r.deckDirty = false;
        } catch (JsonProcessingException e) {
            throw new IllegalStateException(e);
        }
    }

    // ---------------------------------------------------------------- distributed lock

    private <T> T locked(String key, Supplier<T> fn) {
        String lockKey = LOCK + key, token = UUID.randomUUID().toString();
        long until = now() + 3_000;
        while (!Boolean.TRUE.equals(redis.opsForValue().setIfAbsent(lockKey, token, LOCK_LEASE))) {
            if (now() > until) throw new GameException("BUSY", "table busy");
            try {
                Thread.sleep(10);
            } catch (InterruptedException e) {
                Thread.currentThread().interrupt();
                throw new GameException("BUSY", "interrupted");
            }
        }
        try {
            return fn.get();
        } finally {
            redis.execute(CAS_DEL, List.of(lockKey), token);
        }
    }

    private void lockedDo(String key, Runnable fn) {
        locked(key, () -> {
            fn.run();
            return null;
        });
    }

    private void tryLockedDo(String key, Runnable fn) {
        String lockKey = LOCK + key, token = UUID.randomUUID().toString();
        if (!Boolean.TRUE.equals(redis.opsForValue().setIfAbsent(lockKey, token, LOCK_LEASE))) return;
        try {
            fn.run();
        } finally {
            redis.execute(CAS_DEL, List.of(lockKey), token);
        }
    }

    // ---------------------------------------------------------------- types

    private static final class Room {
        GameRoomState s;
        List<String> deck = new ArrayList<>();
        final Map<Long, PlayerHand> hands = new HashMap<>();
        final Set<Long> dirtyHands = new HashSet<>();
        boolean deckDirty;

        PlayerHand hand(long uid) {
            return hands.computeIfAbsent(uid, k -> new PlayerHand());
        }
    }

    public static class GameException extends RuntimeException {
        final String code;

        public GameException(String code, String msg) {
            super(msg);
            this.code = code;
        }
    }

    @Controller
    @RequiredArgsConstructor
    public static class Gateway {
        private final GameRoomService rooms;

        @MessageMapping("/rummy")
        public void onAction(@Payload ClientAction action, Principal principal) {
            rooms.handle(Long.parseLong(principal.getName()), action);
        }

        @EventListener
        public void onDisconnect(SessionDisconnectEvent e) {
            if (e.getUser() != null) rooms.disconnected(Long.parseLong(e.getUser().getName()));
        }
    }
}
