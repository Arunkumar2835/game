package com.rummy.game;

import com.fasterxml.jackson.annotation.JsonInclude;
import com.fasterxml.jackson.annotation.JsonSubTypes;
import com.fasterxml.jackson.annotation.JsonTypeInfo;
import com.fasterxml.jackson.annotation.JsonTypeName;
import com.rummy.engine.Card;

import java.util.List;

public final class WsEvents {

    private WsEvents() {}

    public static final String CLIENT_DEST = "/app/rummy";
    public static final String TABLE_TOPIC = "/topic/rummy.";
    public static final String USER_QUEUE = "/queue/rummy";

    public enum ClientType { JOIN_TABLE, DRAW_DECK, DRAW_DISCARD, DISCARD, DROP, DECLARE }

    /** JOIN_TABLE: seats, buyIn. DISCARD: card, groups (optional layout). DECLARE: card (finish), groups (13 cards). */
    @JsonInclude(JsonInclude.Include.NON_NULL)
    public record ClientAction(ClientType t, Integer seats, Long buyIn, String card, List<List<String>> groups) {}

    @JsonInclude(JsonInclude.Include.NON_NULL)
    @JsonTypeInfo(use = JsonTypeInfo.Id.NAME, include = JsonTypeInfo.As.PROPERTY, property = "t")
    @JsonSubTypes({
            @JsonSubTypes.Type(RoomJoined.class), @JsonSubTypes.Type(DealHand.class), @JsonSubTypes.Type(TurnUpdate.class),
            @JsonSubTypes.Type(PlayerAction.class), @JsonSubTypes.Type(RoundResult.class),
            @JsonSubTypes.Type(Err.class)})
    public sealed interface ServerEvent permits RoomJoined, DealHand, TurnUpdate, PlayerAction, RoundResult, Err {}

    /** Private (user queue) only: lobby snapshot on join / reconnect while WAITING. cap = table size, deadline = fill-wait end. */
    @JsonTypeName("ROOM_JOINED")
    public record RoomJoined(String room, int seat, int cap, long buyIn, String phase, Long deadline,
                             List<SeatView> seats) implements ServerEvent {}

    /** Private (user queue) only. */
    @JsonTypeName("DEAL_HAND")
    public record DealHand(String room, int seat, List<String> hand, String wild, String wildRank, String top,
                           List<SeatView> seats) implements ServerEvent {}

    @JsonTypeName("TURN_UPDATE")
    public record TurnUpdate(String room, long seq, String phase, Integer seat, Long uid, Long deadline,
                             String top, Integer deck, String wild, List<SeatView> seats) implements ServerEvent {}

    /** Broadcast omits card on DRAW_DECK; the drawer gets a private copy with the card. */
    @JsonTypeName("PLAYER_ACTION")
    public record PlayerAction(String room, long seq, long uid, ClientType a, String card, Integer pts,
                               Boolean auto) implements ServerEvent {}

    @JsonTypeName("ROUND_RESULT")
    public record RoundResult(String room, long winner, String wild, Long payout, List<Score> scores)
            implements ServerEvent {}

    @JsonTypeName("ERROR")
    public record Err(String code, String msg) implements ServerEvent {}

    @JsonInclude(JsonInclude.Include.NON_NULL)
    public record SeatView(int s, long uid, String st, boolean on, int n) {}

    @JsonInclude(JsonInclude.Include.NON_NULL)
    public record Score(long uid, int seat, String st, int pts, List<List<String>> groups) {}

    /** Compact card code: rank(A23456789TJQK) + suit(SHDC) + deckIndex, printed joker = "PJ" + index. */
    public static final class CardCodec {
        private static final String RANKS = "A23456789TJQK";
        private static final String SUITS = "SHDC";

        private CardCodec() {}

        public static String encode(Card c) {
            if (c.printedJoker()) return "PJ" + c.deckIndex();
            return "" + RANKS.charAt(c.rank().ordinal()) + SUITS.charAt(c.suit().ordinal()) + c.deckIndex();
        }

        public static Card decode(String code) {
            if (code == null || code.length() < 3) throw new IllegalArgumentException("bad card " + code);
            int idx = Integer.parseInt(code.substring(2));
            if (code.startsWith("PJ")) return Card.printedJoker(idx);
            int r = RANKS.indexOf(code.charAt(0)), s = SUITS.indexOf(code.charAt(1));
            if (r < 0 || s < 0) throw new IllegalArgumentException("bad card " + code);
            return Card.of(Card.Rank.values()[r], Card.Suit.values()[s], idx);
        }

        public static List<Card> decode(List<String> codes) {
            return codes.stream().map(CardCodec::decode).toList();
        }
    }
}
