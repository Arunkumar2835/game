package com.rummy.engine;

import java.security.SecureRandom;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;

public class DeckService {

    public static final int DECKS = 2;
    public static final int PRINTED_JOKERS = 2;
    public static final int SHOE_SIZE = DECKS * 52 + PRINTED_JOKERS;

    public record Shoe(List<Card> cards, Card wildJokerCard, Card.Rank wildJokerRank) {}

    private final SecureRandom random;

    public DeckService() {
        this(new SecureRandom());
    }

    public DeckService(SecureRandom random) {
        this.random = random;
    }

    public List<Card> buildShoe() {
        List<Card> cards = new ArrayList<>(SHOE_SIZE);
        for (int d = 0; d < DECKS; d++) {
            for (Card.Suit suit : Card.Suit.values()) {
                for (Card.Rank rank : Card.Rank.values()) {
                    cards.add(Card.of(rank, suit, d));
                }
            }
        }
        for (int j = 0; j < PRINTED_JOKERS; j++) {
            cards.add(Card.printedJoker(j));
        }
        return cards;
    }

    public void shuffle(List<Card> cards) {
        for (int i = cards.size() - 1; i > 0; i--) {
            Collections.swap(cards, i, random.nextInt(i + 1));
        }
    }

    /** Shuffles a fresh shoe and removes one random card face-up as the wild joker indicator. */
    public Shoe newShuffledShoe() {
        List<Card> cards = buildShoe();
        shuffle(cards);
        Card cut = cards.remove(random.nextInt(cards.size()));
        // Printed joker cut as indicator: Aces become wild.
        Card.Rank wild = cut.printedJoker() ? Card.Rank.ACE : cut.rank();
        return new Shoe(cards, cut, wild);
    }
}
