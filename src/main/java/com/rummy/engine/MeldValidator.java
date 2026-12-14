package com.rummy.engine;

import java.util.ArrayList;
import java.util.EnumSet;
import java.util.HashSet;
import java.util.List;
import java.util.Set;

public class MeldValidator {

    public static final int MAX_POINTS = 80;
    public static final int HAND_SIZE = 13;

    public enum MeldType { PURE_SEQUENCE, IMPURE_SEQUENCE, SET, INVALID }

    public record GroupResult(List<Card> cards, MeldType type, int points) {}

    public record DeclareResult(boolean valid, int points, List<GroupResult> groups) {}

    public MeldType classify(List<Card> group, Card.Rank wildRank) {
        if (group == null || group.size() < 3) return MeldType.INVALID;
        if (isPureSequence(group)) return MeldType.PURE_SEQUENCE;
        if (isImpureSequence(group, wildRank)) return MeldType.IMPURE_SEQUENCE;
        if (isSet(group, wildRank)) return MeldType.SET;
        return MeldType.INVALID;
    }

    /** Natural run in one suit; wild-rank cards count only at their face value, printed jokers never allowed. */
    public boolean isPureSequence(List<Card> group) {
        if (group.size() < 3) return false;
        Card.Suit suit = null;
        List<Integer> values = new ArrayList<>();
        for (Card c : group) {
            if (c.printedJoker()) return false;
            if (suit == null) suit = c.suit();
            else if (c.suit() != suit) return false;
            values.add(c.rank().value());
        }
        return fitsRun(values, 0) || fitsRun(aceHigh(values), 0);
    }

    public boolean isImpureSequence(List<Card> group, Card.Rank wildRank) {
        if (group.size() < 3) return false;
        Card.Suit suit = null;
        List<Integer> values = new ArrayList<>();
        int jokers = 0;
        for (Card c : group) {
            // A wild card can always fill its own natural slot, so treating it as a joker is never worse.
            if (c.isJoker(wildRank)) { jokers++; continue; }
            if (suit == null) suit = c.suit();
            else if (c.suit() != suit) return false;
            values.add(c.rank().value());
        }
        // All-joker groups are scored as SET, not as a sequence.
        if (jokers == 0 || values.isEmpty()) return false;
        return fitsRun(values, jokers) || fitsRun(aceHigh(values), jokers);
    }

    public boolean isSet(List<Card> group, Card.Rank wildRank) {
        if (group.size() < 3 || group.size() > 4) return false;
        Card.Rank rank = null;
        Set<Card.Suit> suits = EnumSet.noneOf(Card.Suit.class);
        for (Card c : group) {
            if (c.isJoker(wildRank)) continue;
            if (rank == null) rank = c.rank();
            else if (c.rank() != rank) return false;
            if (!suits.add(c.suit())) return false;
        }
        return true;
    }

    public DeclareResult evaluate(List<List<Card>> groups, Card.Rank wildRank) {
        List<GroupResult> results = new ArrayList<>();
        int pure = 0, sequences = 0;
        for (List<Card> g : groups) {
            MeldType t = classify(g, wildRank);
            if (t == MeldType.PURE_SEQUENCE) pure++;
            if (t == MeldType.PURE_SEQUENCE || t == MeldType.IMPURE_SEQUENCE) sequences++;
            results.add(new GroupResult(g, t, sum(g, wildRank)));
        }

        int points = 0;
        List<GroupResult> scored = new ArrayList<>();
        for (GroupResult r : results) {
            boolean counts;
            if (pure == 0) counts = true;
            else if (sequences < 2) counts = r.type() != MeldType.PURE_SEQUENCE;
            else counts = r.type() == MeldType.INVALID;
            int p = counts ? r.points() : 0;
            points += p;
            scored.add(new GroupResult(r.cards(), r.type(), p));
        }
        points = Math.min(points, MAX_POINTS);

        boolean valid = pure >= 1 && sequences >= 2 && points == 0
                && results.stream().noneMatch(r -> r.type() == MeldType.INVALID);
        return new DeclareResult(valid, points, scored);
    }

    /** Declaring player's result: 0 on a valid show, full 80 on a false declare. */
    public DeclareResult declare(List<List<Card>> groups, Card.Rank wildRank) {
        DeclareResult r = evaluate(groups, wildRank);
        boolean valid = r.valid() && countCards(groups) == HAND_SIZE && noDuplicateCards(groups);
        return new DeclareResult(valid, valid ? 0 : MAX_POINTS, r.groups());
    }

    private static boolean fitsRun(List<Integer> values, int jokers) {
        Set<Integer> distinct = new HashSet<>(values);
        if (distinct.size() != values.size()) return false;
        int min = values.stream().mapToInt(Integer::intValue).min().orElseThrow();
        int max = values.stream().mapToInt(Integer::intValue).max().orElseThrow();
        if (min < 1 || max > 14) return false;
        int gaps = (max - min + 1) - values.size();
        if (gaps > jokers) return false;
        // Leftover jokers extend the run; total length must stay within A..A (14 slots).
        return values.size() + jokers <= 14;
    }

    /** Remaps Ace to 14 so Q-K-A is a run; K-A-2 never fits either mapping. */
    private static List<Integer> aceHigh(List<Integer> values) {
        List<Integer> out = new ArrayList<>(values.size());
        for (int v : values) out.add(v == 1 ? 14 : v);
        return out;
    }

    private static int sum(List<Card> cards, Card.Rank wildRank) {
        return cards.stream().mapToInt(c -> c.penaltyPoints(wildRank)).sum();
    }

    private static int countCards(List<List<Card>> groups) {
        return groups.stream().mapToInt(List::size).sum();
    }

    private static boolean noDuplicateCards(List<List<Card>> groups) {
        Set<Card> seen = new HashSet<>();
        for (List<Card> g : groups) for (Card c : g) if (!seen.add(c)) return false;
        return true;
    }
}
