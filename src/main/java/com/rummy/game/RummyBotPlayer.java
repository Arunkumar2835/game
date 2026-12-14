package com.rummy.game;

import com.fasterxml.jackson.databind.ObjectMapper;
import com.rummy.engine.Card;
import com.rummy.engine.MeldValidator;
import com.rummy.engine.MeldValidator.MeldType;
import com.rummy.game.GameRoomState.Phase;
import com.rummy.game.GameRoomState.PlayerHand;
import com.rummy.game.GameRoomState.Seat;
import com.rummy.game.WsEvents.CardCodec;
import com.rummy.game.WsEvents.ClientAction;
import com.rummy.game.WsEvents.ClientType;
import lombok.Builder;
import lombok.RequiredArgsConstructor;
import lombok.Value;
import lombok.extern.slf4j.Slf4j;
import org.springframework.boot.autoconfigure.condition.ConditionalOnProperty;
import org.springframework.data.redis.core.Cursor;
import org.springframework.data.redis.core.ScanOptions;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.scheduling.annotation.Scheduled;
import org.springframework.stereotype.Component;

import java.util.*;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.ThreadLocalRandom;

/**
 * Server-side bot. Bot accounts are real users rows (rummy.bot.user-ids) and pay buy-ins through the ledger,
 * so they must hold coins. Bots act only through GameRoomService.handle and read only their own hand field.
 */
@Slf4j
@Component
@RequiredArgsConstructor
@ConditionalOnProperty(name = "rummy.bot.enabled", havingValue = "true", matchIfMissing = true)
public class RummyBotPlayer {

    @org.springframework.beans.factory.annotation.Value("${rummy.bot.user-ids:}")
    private List<Long> botIds = new ArrayList<>();
    @org.springframework.beans.factory.annotation.Value("${rummy.bot.match-timeout-ms:20000}")
    private long matchTimeoutMs;
    @org.springframework.beans.factory.annotation.Value("${rummy.bot.think-min-ms:1500}")
    private long thinkMinMs;
    @org.springframework.beans.factory.annotation.Value("${rummy.bot.think-max-ms:4000}")
    private long thinkMaxMs;

    private static final int MAX_JOKERS_PER_MELD = 3;

    private final StringRedisTemplate redis;
    private final ObjectMapper json;
    private final GameRoomService rooms;
    private final MeldValidator validator = new MeldValidator();
    private final Map<Long, Pending> pending = new ConcurrentHashMap<>();

    private record Pending(String step, long at) {}

    // ---------------------------------------------------------------- matchmaking fill

    @Scheduled(fixedDelay = 1_000)
    public void fillWaitingTables() {
        if (botIds.isEmpty()) return;
        long now = System.currentTimeMillis();
        List<String> buckets = new ArrayList<>();
        try (Cursor<String> c = redis.scan(ScanOptions.scanOptions().match(GameRoomService.BUCKET + "*").count(200).build())) {
            c.forEachRemaining(buckets::add);
        } catch (RuntimeException e) {
            log.warn("bot bucket scan failed", e);
            return;
        }
        for (String bucket : buckets) {
            String roomId = redis.opsForValue().get(bucket);
            GameRoomState s = roomId == null ? null : loadState(roomId);
            if (s == null || s.getPhase() != Phase.WAITING) continue;
            // Only rescue a lone human; 2+ humans already start via the fill-wait deadline.
            if (s.getPlayers().size() != 1 || isBot(s.getPlayers().get(0).getUserId())) continue;
            if (now - s.getCreatedAt() < matchTimeoutMs) continue;
            fill(roomId, s);
        }
    }

    private void fill(String roomId, GameRoomState s) {
        int need = s.getSeats() - s.getPlayers().size();
        for (long bot : botIds) {
            if (need == 0) return;
            if (Boolean.TRUE.equals(redis.hasKey(GameRoomService.USER + bot))) continue;
            rooms.handle(bot, new ClientAction(ClientType.JOIN_TABLE, s.getSeats(), s.getBuyIn(), null, null));
            String seated = redis.opsForValue().get(GameRoomService.USER + bot);
            if (!roomId.equals(seated)) {
                log.warn("bot {} failed to join room {} (seated={})", bot, roomId, seated);
                if (seated == null) continue;
                return;
            }
            need--;
            GameRoomState after = loadState(roomId);
            if (after == null || after.getPhase() != Phase.WAITING) return;
        }
        if (need > 0) log.warn("bot pool exhausted for room {} ({} seats empty)", roomId, need);
    }

    // ---------------------------------------------------------------- turn loop

    @Scheduled(fixedDelay = 300)
    public void playTurns() {
        long now = System.currentTimeMillis();
        for (long bot : botIds) {
            String roomId = redis.opsForValue().get(GameRoomService.USER + bot);
            if (roomId == null) {
                pending.remove(bot);
                continue;
            }
            try {
                step(bot, roomId, now);
            } catch (RuntimeException e) {
                log.error("bot {} step failed room={}", bot, roomId, e);
            }
        }
    }

    private void step(long bot, String roomId, long now) {
        GameRoomState s = loadState(roomId);
        if (s == null || (s.getPhase() != Phase.AWAIT_DRAW && s.getPhase() != Phase.AWAIT_DISCARD)) return;
        Seat cur = s.current();
        if (cur.getUserId() != bot || cur.getStatus() != GameRoomState.SeatStatus.ACTIVE) return;

        String stepKey = s.getTurnSeq() + ":" + s.getPhase();
        Pending p = pending.get(bot);
        if (p == null || !p.step().equals(stepKey)) {
            long think = s.getPhase() == Phase.AWAIT_DRAW
                    ? ThreadLocalRandom.current().nextLong(thinkMinMs, thinkMaxMs + 1)
                    : ThreadLocalRandom.current().nextLong(600, 1_500);
            pending.put(bot, new Pending(stepKey, now + think));
            return;
        }
        if (now < p.at()) return;
        pending.remove(bot);

        PlayerHand hand = loadHand(roomId, bot);
        if (hand == null) return;
        Card.Rank wild = Card.Rank.valueOf(s.getWildRank());
        ClientAction action = s.getPhase() == Phase.AWAIT_DRAW
                ? chooseDraw(hand.getCards(), s.top(), wild)
                : chooseDiscard(hand.getCards(), s.isDrewFromDiscard() ? s.getLastDrawn() : null, wild);
        rooms.handle(bot, action);
    }

    // ---------------------------------------------------------------- decisions

    ClientAction chooseDraw(List<String> hand, String top, Card.Rank wild) {
        if (top != null && !CardCodec.decode(top).isJoker(wild)) {
            Arrangement before = best(hand, wild);
            List<String> with = new ArrayList<>(hand);
            with.add(top);
            Arrangement after = best(with, wild);
            boolean completes = after.melded().contains(top) && after.meldedCount() > before.meldedCount();
            if (completes) return new ClientAction(ClientType.DRAW_DISCARD, null, null, null, null);
        }
        return new ClientAction(ClientType.DRAW_DECK, null, null, null, null);
    }

    ClientAction chooseDiscard(List<String> hand, String forbidden, Card.Rank wild) {
        String bestCard = null;
        Arrangement bestArr = null;
        long bestKey = Long.MAX_VALUE;
        Set<String> tried = new HashSet<>();
        for (String c : hand) {
            if (c.equals(forbidden) || !tried.add(c.substring(0, 2))) continue;
            List<String> rest = new ArrayList<>(hand);
            rest.remove(c);
            Arrangement a = best(rest, wild);
            Card card = CardCodec.decode(c);
            // Lower official points, then lower raw deadwood, then shed the highest-value non-joker.
            long key = a.score() * 100L + (card.isJoker(wild) ? 99 : 20 - card.penaltyPoints(wild));
            if (key < bestKey) {
                bestKey = key;
                bestCard = c;
                bestArr = a;
            }
        }
        if (bestCard == null) bestCard = hand.get(0);
        if (bestArr == null) {
            List<String> rest = new ArrayList<>(hand);
            rest.remove(bestCard);
            bestArr = best(rest, wild);
        }
        List<List<String>> layout = bestArr.layout();
        if (bestArr.getDeadwood().isEmpty() && bestArr.getPoints() == 0
                && validator.declare(layout.stream().map(CardCodec::decode).toList(), wild).valid()) {
            return new ClientAction(ClientType.DECLARE, null, null, bestCard, layout);
        }
        return new ClientAction(ClientType.DISCARD, null, null, bestCard, layout);
    }

    // ---------------------------------------------------------------- hand search

    @Value
    @Builder
    static class Arrangement {
        List<List<String>> melds;
        List<String> deadwood;
        int points;
        int raw;

        long score() { return points * 1_000L + raw; }

        Set<String> melded() {
            Set<String> out = new HashSet<>();
            melds.forEach(out::addAll);
            return out;
        }

        int meldedCount() { return melds.stream().mapToInt(List::size).sum(); }

        List<List<String>> layout() {
            List<List<String>> out = new ArrayList<>(melds);
            if (!deadwood.isEmpty()) out.add(deadwood);
            return out;
        }
    }

    private record Cand(int mask, MeldType type) {}

    Arrangement best(List<String> codes, Card.Rank wild) {
        List<Card> cards = codes.stream().map(CardCodec::decode).toList();
        int n = cards.size();
        Search search = new Search(cards, wild, candidates(cards, wild));
        int all = (1 << n) - 1;
        // Prefer a valid shape (pure + 2nd sequence); else keep a pure sequence; else just minimise deadwood.
        List<Cand> chosen = search.solve(all, 1, 2);
        if (chosen == null) chosen = search.solve(all, 1, 0);
        if (chosen == null) chosen = search.solve(all, 0, 0);

        List<List<String>> melds = new ArrayList<>();
        int covered = 0;
        for (Cand c : chosen) {
            melds.add(codesOf(codes, c.mask()));
            covered |= c.mask();
        }
        List<String> dead = new ArrayList<>();
        for (int i = 0; i < n; i++) if ((covered & (1 << i)) == 0) dead.add(codes.get(i));
        absorbJokers(melds, dead, wild);

        List<List<Card>> groups = new ArrayList<>();
        melds.forEach(m -> groups.add(m.stream().map(CardCodec::decode).toList()));
        dead.forEach(d -> groups.add(List.of(CardCodec.decode(d))));
        int pts = validator.evaluate(groups, wild).points();
        int raw = dead.stream().mapToInt(d -> CardCodec.decode(d).penaltyPoints(wild)).sum();
        return Arrangement.builder().melds(melds).deadwood(dead).points(pts).raw(raw).build();
    }

    /** Leftover jokers are 0 points but make a declare invalid as singletons; fold them into any meld that stays valid. */
    private void absorbJokers(List<List<String>> melds, List<String> dead, Card.Rank wild) {
        for (Iterator<String> it = dead.iterator(); it.hasNext(); ) {
            String j = it.next();
            if (!CardCodec.decode(j).isJoker(wild)) continue;
            for (List<String> m : melds) {
                List<String> grown = new ArrayList<>(m);
                grown.add(j);
                MeldType before = validator.classify(m.stream().map(CardCodec::decode).toList(), wild);
                MeldType after = validator.classify(grown.stream().map(CardCodec::decode).toList(), wild);
                boolean keepsPure = before != MeldType.PURE_SEQUENCE || after == MeldType.PURE_SEQUENCE;
                if (after != MeldType.INVALID && keepsPure) {
                    m.add(j);
                    it.remove();
                    break;
                }
            }
        }
    }

    private List<Cand> candidates(List<Card> cards, Card.Rank wild) {
        int n = cards.size();
        List<Integer> jokers = new ArrayList<>();
        for (int i = 0; i < n; i++) if (cards.get(i).isJoker(wild)) jokers.add(i);

        Map<Integer, MeldType> found = new LinkedHashMap<>();
        // Sequences: natural cards of one suit (wild-rank cards may sit at face value) plus 0..k jokers.
        for (Card.Suit suit : Card.Suit.values()) {
            List<Integer> idx = new ArrayList<>();
            for (int i = 0; i < n; i++) if (!cards.get(i).printedJoker() && cards.get(i).suit() == suit) idx.add(i);
            addCombos(cards, wild, idx, jokers, 1, 13, found, true);
        }
        // Sets: same rank, distinct suits, padded with jokers to 3..4.
        for (Card.Rank rank : Card.Rank.values()) {
            List<Integer> idx = new ArrayList<>();
            for (int i = 0; i < n; i++) if (!cards.get(i).isJoker(wild) && cards.get(i).rank() == rank) idx.add(i);
            addCombos(cards, wild, idx, jokers, 1, 4, found, false);
        }
        List<Cand> out = new ArrayList<>();
        found.forEach((m, t) -> out.add(new Cand(m, t)));
        return out;
    }

    private void addCombos(List<Card> cards, Card.Rank wild, List<Integer> naturals, List<Integer> jokers,
                           int minNat, int maxSize, Map<Integer, MeldType> found, boolean sequence) {
        int m = Math.min(naturals.size(), 12);
        for (int sub = 1; sub < (1 << m); sub++) {
            int bits = 0, natCount = Integer.bitCount(sub);
            if (natCount < minNat || natCount > maxSize) continue;
            for (int b = 0; b < m; b++) if ((sub & (1 << b)) != 0) bits |= 1 << naturals.get(b);
            final int natMask = bits;
            List<Integer> freeJ = jokers.stream().filter(j -> (natMask & (1 << j)) == 0).toList();
            int maxJ = Math.min(Math.min(freeJ.size(), MAX_JOKERS_PER_MELD), maxSize - natCount);
            for (int jSub = 0; jSub < (1 << freeJ.size()); jSub++) {
                int k = Integer.bitCount(jSub);
                if (k > maxJ || natCount + k < 3) continue;
                int mask = natMask;
                for (int b = 0; b < freeJ.size(); b++) if ((jSub & (1 << b)) != 0) mask |= 1 << freeJ.get(b);
                if (found.containsKey(mask)) continue;
                MeldType t = validator.classify(group(cards, mask), wild);
                if (t == MeldType.INVALID) continue;
                if (sequence == (t == MeldType.SET)) continue;
                found.put(mask, t);
            }
        }
    }

    /** Memoised min-deadwood partition over card bitmasks, with a required count of pure sequences / sequences. */
    private static final class Search {
        private static final int INF = Integer.MAX_VALUE / 4;
        final List<Card> cards;
        final Card.Rank wild;
        final List<Cand> cands;
        final List<List<Integer>> byCard = new ArrayList<>();
        final int[] memo;
        final int[] pick;

        Search(List<Card> cards, Card.Rank wild, List<Cand> cands) {
            this.cards = cards;
            this.wild = wild;
            this.cands = cands;
            for (int i = 0; i < cards.size(); i++) {
                List<Integer> l = new ArrayList<>();
                for (int c = 0; c < cands.size(); c++) if ((cands.get(c).mask() & (1 << i)) != 0) l.add(c);
                byCard.add(l);
            }
            memo = new int[(1 << cards.size()) * 6];
            pick = new int[memo.length];
            Arrays.fill(memo, -1);
        }

        List<Cand> solve(int mask, int needPure, int needSeq) {
            if (f(mask, needPure, needSeq) >= INF) return null;
            List<Cand> out = new ArrayList<>();
            int np = needPure, ns = needSeq;
            while (mask != 0) {
                int p = pick[key(mask, np, ns)];
                if (p < 0) {
                    mask &= ~(1 << Integer.numberOfTrailingZeros(mask));
                    continue;
                }
                Cand c = cands.get(p);
                out.add(c);
                mask &= ~c.mask();
                np = Math.max(0, np - (c.type() == MeldType.PURE_SEQUENCE ? 1 : 0));
                ns = Math.max(0, ns - (c.type() != MeldType.SET ? 1 : 0));
            }
            return out;
        }

        private int f(int mask, int np, int ns) {
            if (mask == 0) return np == 0 && ns == 0 ? 0 : INF;
            int k = key(mask, np, ns);
            if (memo[k] >= 0) return memo[k];
            int i = Integer.numberOfTrailingZeros(mask);
            int best = cards.get(i).penaltyPoints(wild) + f(mask & ~(1 << i), np, ns);
            int bestPick = -1;
            if (best > INF) best = INF;
            for (int ci : byCard.get(i)) {
                Cand c = cands.get(ci);
                if ((c.mask() & ~mask) != 0) continue;
                int v = f(mask & ~c.mask(),
                        Math.max(0, np - (c.type() == MeldType.PURE_SEQUENCE ? 1 : 0)),
                        Math.max(0, ns - (c.type() != MeldType.SET ? 1 : 0)));
                // Ties favour melding over leaving 0-point jokers loose.
                if (v < best || (v == best && bestPick == -1 && v < INF)) {
                    best = v;
                    bestPick = ci;
                }
            }
            memo[k] = best;
            pick[k] = bestPick;
            return best;
        }

        private static int key(int mask, int np, int ns) {
            return mask * 6 + np * 3 + ns;
        }
    }

    // ---------------------------------------------------------------- helpers

    private static List<Card> group(List<Card> cards, int mask) {
        List<Card> g = new ArrayList<>(Integer.bitCount(mask));
        for (int r = mask; r != 0; r &= r - 1) g.add(cards.get(Integer.numberOfTrailingZeros(r)));
        return g;
    }

    private static List<String> codesOf(List<String> codes, int mask) {
        List<String> g = new ArrayList<>(Integer.bitCount(mask));
        for (int r = mask; r != 0; r &= r - 1) g.add(codes.get(Integer.numberOfTrailingZeros(r)));
        return g;
    }

    private boolean isBot(long uid) {
        return botIds.contains(uid);
    }

    private GameRoomState loadState(String roomId) {
        Object raw = redis.opsForHash().get(GameRoomService.ROOM + roomId, GameRoomService.F_STATE);
        if (raw == null) return null;
        try {
            return json.readValue((String) raw, GameRoomState.class);
        } catch (Exception e) {
            log.warn("bot could not read room {}", roomId, e);
            return null;
        }
    }

    private PlayerHand loadHand(String roomId, long bot) {
        Object raw = redis.opsForHash().get(GameRoomService.ROOM + roomId, GameRoomService.F_HAND + bot);
        if (raw == null) return null;
        try {
            return json.readValue((String) raw, PlayerHand.class);
        } catch (Exception e) {
            log.warn("bot {} could not read hand in room {}", bot, roomId, e);
            return null;
        }
    }
}
