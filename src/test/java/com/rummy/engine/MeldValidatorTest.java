package com.rummy.engine;

import static com.rummy.engine.Card.Rank.*;
import static com.rummy.engine.Card.Suit.*;
import static org.junit.jupiter.api.Assertions.*;

import com.rummy.engine.MeldValidator.DeclareResult;
import com.rummy.engine.MeldValidator.MeldType;
import java.security.SecureRandom;
import java.util.HashSet;
import java.util.List;
import org.junit.jupiter.api.Nested;
import org.junit.jupiter.api.Test;

class MeldValidatorTest {

    private static final Card.Rank WILD = FIVE;
    private final MeldValidator v = new MeldValidator();

    private static Card c(Card.Rank r, Card.Suit s) { return Card.of(r, s, 0); }
    private static Card c(Card.Rank r, Card.Suit s, int deck) { return Card.of(r, s, deck); }
    private static Card pj() { return Card.printedJoker(0); }

    @Nested
    class Declare {

        @Test
        void validDeclare() {
            List<List<Card>> hand = List.of(
                    List.of(c(ACE, HEARTS), c(TWO, HEARTS), c(THREE, HEARTS), c(FOUR, HEARTS)),
                    List.of(c(NINE, SPADES), pj(), c(JACK, SPADES)),
                    List.of(c(KING, CLUBS), c(KING, DIAMONDS), c(KING, SPADES)),
                    List.of(c(SEVEN, CLUBS), c(SEVEN, HEARTS), c(FIVE, DIAMONDS)));
            DeclareResult r = v.declare(hand, WILD);
            assertTrue(r.valid());
            assertEquals(0, r.points());
        }

        @Test
        void falseDeclareNoPureSequenceIsFull80() {
            List<List<Card>> hand = List.of(
                    List.of(c(ACE, HEARTS), pj(), c(THREE, HEARTS), c(FOUR, HEARTS)),
                    List.of(c(NINE, SPADES), c(FIVE, CLUBS), c(JACK, SPADES)),
                    List.of(c(KING, CLUBS), c(KING, DIAMONDS), c(KING, SPADES)),
                    List.of(c(SEVEN, CLUBS), c(SEVEN, HEARTS), c(SEVEN, DIAMONDS)));
            DeclareResult r = v.declare(hand, WILD);
            assertFalse(r.valid());
            assertEquals(80, r.points());
        }

        @Test
        void falseDeclareOnlyOneSequenceIs80() {
            List<List<Card>> hand = List.of(
                    List.of(c(ACE, HEARTS), c(TWO, HEARTS), c(THREE, HEARTS), c(FOUR, HEARTS)),
                    List.of(c(NINE, SPADES), c(NINE, CLUBS), c(NINE, HEARTS)),
                    List.of(c(KING, CLUBS), c(KING, DIAMONDS), c(KING, SPADES)),
                    List.of(c(SEVEN, CLUBS), c(SEVEN, HEARTS), c(SEVEN, DIAMONDS)));
            assertEquals(80, v.declare(hand, WILD).points());
        }

        @Test
        void falseDeclareWrongCardCountIs80() {
            List<List<Card>> hand = List.of(
                    List.of(c(ACE, HEARTS), c(TWO, HEARTS), c(THREE, HEARTS)),
                    List.of(c(NINE, SPADES), pj(), c(JACK, SPADES)));
            assertEquals(80, v.declare(hand, WILD).points());
        }

        @Test
        void falseDeclareDuplicatePhysicalCardIs80() {
            Card dup = c(KING, CLUBS);
            List<List<Card>> hand = List.of(
                    List.of(c(ACE, HEARTS), c(TWO, HEARTS), c(THREE, HEARTS), c(FOUR, HEARTS)),
                    List.of(c(NINE, SPADES), pj(), c(JACK, SPADES)),
                    List.of(dup, c(KING, DIAMONDS), c(KING, SPADES)),
                    List.of(dup, c(SEVEN, HEARTS), c(FIVE, DIAMONDS)));
            assertEquals(80, v.declare(hand, WILD).points());
        }
    }

    @Nested
    class Deadwood {

        @Test
        void noPureSequenceCountsEverythingExceptJokers() {
            List<List<Card>> hand = List.of(
                    List.of(c(TWO, HEARTS), pj(), c(FOUR, HEARTS)),
                    List.of(c(THREE, CLUBS), c(SIX, SPADES), c(EIGHT, DIAMONDS)));
            assertEquals(2 + 4 + 3 + 6 + 8, v.evaluate(hand, WILD).points());
        }

        @Test
        void pureButNoSecondSequenceExcludesOnlyPure() {
            List<List<Card>> hand = List.of(
                    List.of(c(TWO, HEARTS), c(THREE, HEARTS), c(FOUR, HEARTS)),
                    List.of(c(NINE, CLUBS), c(NINE, SPADES), c(NINE, DIAMONDS)),
                    List.of(c(KING, CLUBS)));
            assertEquals(27 + 10, v.evaluate(hand, WILD).points());
        }

        @Test
        void twoSequencesCountsOnlyUnmelded() {
            List<List<Card>> hand = List.of(
                    List.of(c(TWO, HEARTS), c(THREE, HEARTS), c(FOUR, HEARTS)),
                    List.of(c(NINE, SPADES), pj(), c(JACK, SPADES)),
                    List.of(c(KING, CLUBS), c(QUEEN, DIAMONDS)),
                    List.of(c(SIX, CLUBS), c(FIVE, SPADES)));
            assertEquals(10 + 10 + 6, v.evaluate(hand, WILD).points());
        }

        @Test
        void cappedAt80() {
            List<List<Card>> hand = List.of(
                    List.of(c(KING, HEARTS), c(QUEEN, CLUBS), c(JACK, SPADES), c(TEN, DIAMONDS)),
                    List.of(c(KING, SPADES), c(QUEEN, HEARTS), c(JACK, CLUBS), c(TEN, HEARTS)),
                    List.of(c(KING, DIAMONDS), c(QUEEN, SPADES), c(JACK, DIAMONDS), c(NINE, CLUBS), c(ACE, CLUBS)));
            assertEquals(80, v.evaluate(hand, WILD).points());
        }
    }

    @Nested
    class JokerEdgeCases {

        @Test
        void wildCardAtNaturalPositionStaysPure() {
            assertEquals(MeldType.PURE_SEQUENCE,
                    v.classify(List.of(c(FOUR, SPADES), c(FIVE, SPADES), c(SIX, SPADES)), WILD));
        }

        @Test
        void wildCardSubstitutingMakesImpure() {
            assertEquals(MeldType.IMPURE_SEQUENCE,
                    v.classify(List.of(c(FOUR, SPADES), c(FIVE, HEARTS), c(SIX, SPADES)), WILD));
        }

        @Test
        void printedJokerAlwaysImpure() {
            assertEquals(MeldType.IMPURE_SEQUENCE,
                    v.classify(List.of(c(FOUR, SPADES), pj(), c(SIX, SPADES)), WILD));
            assertFalse(v.isPureSequence(List.of(c(FOUR, SPADES), c(FIVE, SPADES), pj())));
        }

        @Test
        void jokerExtendsRunEnd() {
            assertEquals(MeldType.IMPURE_SEQUENCE,
                    v.classify(List.of(c(TEN, CLUBS), c(JACK, CLUBS), pj(), c(FIVE, DIAMONDS)), WILD));
        }

        @Test
        void jokersCannotBridgeTooLargeGap() {
            assertEquals(MeldType.INVALID,
                    v.classify(List.of(c(TWO, CLUBS), pj(), c(SIX, CLUBS)), WILD));
        }

        @Test
        void impureSequenceRejectsMixedSuitNaturals() {
            assertEquals(MeldType.INVALID,
                    v.classify(List.of(c(TWO, CLUBS), pj(), c(FOUR, HEARTS)), WILD));
        }

        @Test
        void setWithJokers() {
            assertEquals(MeldType.SET,
                    v.classify(List.of(c(EIGHT, CLUBS), c(EIGHT, HEARTS), pj()), WILD));
            assertEquals(MeldType.SET,
                    v.classify(List.of(c(EIGHT, CLUBS), c(EIGHT, HEARTS), c(EIGHT, SPADES), pj()), WILD));
        }

        @Test
        void setRejectsSameSuitFromSecondDeck() {
            assertEquals(MeldType.INVALID,
                    v.classify(List.of(c(EIGHT, CLUBS, 0), c(EIGHT, CLUBS, 1), c(EIGHT, SPADES)), WILD));
        }

        @Test
        void setRejectsMoreThanFourCards() {
            assertEquals(MeldType.INVALID, v.classify(List.of(
                    c(EIGHT, CLUBS), c(EIGHT, HEARTS), c(EIGHT, SPADES), c(EIGHT, DIAMONDS), pj()), WILD));
        }

        @Test
        void allJokerGroupIsSetNotSequence() {
            assertEquals(MeldType.SET,
                    v.classify(List.of(pj(), Card.printedJoker(1), c(FIVE, HEARTS)), WILD));
        }

        @Test
        void duplicateRankInSequenceInvalid() {
            assertEquals(MeldType.INVALID,
                    v.classify(List.of(c(SEVEN, CLUBS, 0), c(SEVEN, CLUBS, 1), c(EIGHT, CLUBS)), WILD));
        }

        @Test
        void jokersScoreZero() {
            List<List<Card>> hand = List.of(List.of(pj(), c(FIVE, CLUBS), c(KING, HEARTS)));
            assertEquals(10, v.evaluate(hand, WILD).points());
        }
    }

    @Nested
    class AceWraps {

        @Test
        void aceTwoThreePure() {
            assertEquals(MeldType.PURE_SEQUENCE,
                    v.classify(List.of(c(ACE, HEARTS), c(TWO, HEARTS), c(THREE, HEARTS)), WILD));
        }

        @Test
        void queenKingAcePure() {
            assertEquals(MeldType.PURE_SEQUENCE,
                    v.classify(List.of(c(QUEEN, HEARTS), c(KING, HEARTS), c(ACE, HEARTS)), WILD));
        }

        @Test
        void kingAceTwoInvalid() {
            assertEquals(MeldType.INVALID,
                    v.classify(List.of(c(KING, HEARTS), c(ACE, HEARTS), c(TWO, HEARTS)), WILD));
        }

        @Test
        void kingAceTwoWithJokerStillInvalid() {
            assertEquals(MeldType.INVALID,
                    v.classify(List.of(c(KING, HEARTS), c(ACE, HEARTS), pj(), c(TWO, HEARTS)), WILD));
        }

        @Test
        void aceTwoWithJokerImpure() {
            assertEquals(MeldType.IMPURE_SEQUENCE,
                    v.classify(List.of(c(ACE, SPADES), pj(), c(THREE, SPADES)), WILD));
        }

        @Test
        void queenAceWithJokerForKingImpure() {
            assertEquals(MeldType.IMPURE_SEQUENCE,
                    v.classify(List.of(c(QUEEN, SPADES), c(FIVE, CLUBS), c(ACE, SPADES)), WILD));
        }

        @Test
        void wildAceStillUsableNaturallyInPureQka() {
            assertEquals(MeldType.PURE_SEQUENCE,
                    v.classify(List.of(c(QUEEN, CLUBS), c(KING, CLUBS), c(ACE, CLUBS)), ACE));
        }
    }

    @Nested
    class Deck {

        @Test
        void shoeHas106UniqueCardsAndWildJoker() {
            DeckService ds = new DeckService(new SecureRandom());
            DeckService.Shoe shoe = ds.newShuffledShoe();
            assertEquals(DeckService.SHOE_SIZE - 1, shoe.cards().size());
            assertNotNull(shoe.wildJokerRank());
            assertFalse(shoe.cards().contains(shoe.wildJokerCard()));
            HashSet<Card> all = new HashSet<>(shoe.cards());
            all.add(shoe.wildJokerCard());
            assertEquals(106, all.size());
            assertEquals(2, all.stream().filter(Card::printedJoker).count());
        }
    }
}
