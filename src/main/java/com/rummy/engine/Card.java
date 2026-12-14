package com.rummy.engine;

import java.util.Objects;

public record Card(Suit suit, Rank rank, boolean printedJoker, int deckIndex) {

    public enum Suit { SPADES, HEARTS, DIAMONDS, CLUBS }

    public enum Rank {
        ACE(1, 10), TWO(2, 2), THREE(3, 3), FOUR(4, 4), FIVE(5, 5), SIX(6, 6), SEVEN(7, 7),
        EIGHT(8, 8), NINE(9, 9), TEN(10, 10), JACK(11, 10), QUEEN(12, 10), KING(13, 10);

        private final int value;
        private final int points;

        Rank(int value, int points) {
            this.value = value;
            this.points = points;
        }

        public int value() { return value; }

        public int points() { return points; }
    }

    public Card {
        if (printedJoker) {
            if (suit != null || rank != null) throw new IllegalArgumentException("Printed joker has no suit/rank");
        } else {
            Objects.requireNonNull(suit, "suit");
            Objects.requireNonNull(rank, "rank");
        }
    }

    public static Card of(Rank rank, Suit suit) {
        return new Card(suit, rank, false, 0);
    }

    public static Card of(Rank rank, Suit suit, int deckIndex) {
        return new Card(suit, rank, false, deckIndex);
    }

    public static Card printedJoker(int deckIndex) {
        return new Card(null, null, true, deckIndex);
    }

    public boolean isJoker(Rank wildRank) {
        return printedJoker || rank == wildRank;
    }

    public int penaltyPoints(Rank wildRank) {
        return isJoker(wildRank) ? 0 : rank.points();
    }

    @Override
    public String toString() {
        return printedJoker ? "PJ" + deckIndex : rank + "_" + suit + "#" + deckIndex;
    }
}
