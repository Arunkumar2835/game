package com.rummy.game;

import lombok.AllArgsConstructor;
import lombok.Builder;
import lombok.Data;
import lombok.NoArgsConstructor;

import java.util.ArrayList;
import java.util.List;
import java.util.Optional;

/**
 * Public room state, stored as JSON in Redis hash rummy:room:{id} field "state".
 * Deck lives in field "deck", each hand in field "hand:{uid}" (never part of this object).
 */
@Data
@Builder
@NoArgsConstructor
@AllArgsConstructor
public class GameRoomState {

    public enum Phase { WAITING, AWAIT_DRAW, AWAIT_DISCARD, FINISHED }

    public enum SeatStatus { ACTIVE, DROPPED, WRONG_SHOW, WON }

    private String roomId;
    private int seats;
    private long buyIn;
    private Phase phase;
    @Builder.Default
    private List<Seat> players = new ArrayList<>();
    private int currentSeat;
    private long turnSeq;
    private long turnDeadline;
    private long waitDeadline;
    private String wildCard;
    private String wildRank;
    @Builder.Default
    private List<String> discardPile = new ArrayList<>();
    private int deckCount;
    private String lastDrawn;
    private boolean drewFromDiscard;
    private Long winnerId;
    private long createdAt;

    @Data
    @Builder
    @NoArgsConstructor
    @AllArgsConstructor
    public static class Seat {
        private int seat;
        private long userId;
        @Builder.Default
        private SeatStatus status = SeatStatus.ACTIVE;
        @Builder.Default
        private boolean connected = true;
        // false until the player's first draw: decides first drop (20) vs middle drop (40)
        private boolean hasDrawn;
        private int missedTurns;
        private int handCount;
        private int points;
    }

    /** Private per-player hand, stored only in field hand:{uid}. layout = client's last grouping, used for loser scoring. */
    @Data
    @NoArgsConstructor
    @AllArgsConstructor
    public static class PlayerHand {
        private List<String> cards = new ArrayList<>();
        private List<List<String>> layout;
    }

    public Optional<Seat> seatOf(long uid) {
        return players.stream().filter(p -> p.getUserId() == uid).findFirst();
    }

    public Seat current() {
        return players.get(currentSeat);
    }

    public List<Seat> active() {
        return players.stream().filter(p -> p.getStatus() == SeatStatus.ACTIVE).toList();
    }

    public String top() {
        return discardPile.isEmpty() ? null : discardPile.get(discardPile.size() - 1);
    }

    public boolean full() {
        return players.size() >= seats;
    }
}
