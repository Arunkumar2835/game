package com.socialrummy.economy;

import jakarta.persistence.*;
import lombok.*;
import org.hibernate.annotations.Immutable;
import org.hibernate.annotations.JdbcTypeCode;
import org.hibernate.type.SqlTypes;
import org.springframework.data.jpa.repository.JpaRepository;
import org.springframework.data.jpa.repository.Lock;
import org.springframework.data.jpa.repository.Query;
import org.springframework.data.jpa.repository.QueryHints;
import org.springframework.data.repository.query.Param;
import org.springframework.stereotype.Service;
import org.springframework.transaction.annotation.Transactional;

import java.time.Instant;
import java.util.Comparator;
import java.util.List;
import java.util.Optional;

// Requires @EnableJpaRepositories(considerNestedRepositories = true)
@Service
@RequiredArgsConstructor
public class CoinLedgerService {

    static final long BURN_PERCENT = 5;

    private final UserRepository users;
    private final CoinLedgerRepository ledger;
    private final IapReceiptRepository receipts;
    private final MatchHistoryRepository history;

    @Transactional
    public CoinLedgerEntry buyIn(long userId, String matchId, long amount) {
        requirePositive(amount);
        String key = "BUY_IN:" + matchId + ":" + userId;
        Optional<CoinLedgerEntry> done = ledger.findByIdempotencyKey(key);
        if (done.isPresent()) return done.get();

        User user = users.lockById(userId).orElseThrow(() -> new LedgerException("user not found"));
        done = ledger.findByIdempotencyKey(key);
        if (done.isPresent()) return done.get();

        if (user.getCoinBalance() < amount) throw new InsufficientCoinsException(user.getCoinBalance(), amount);
        return post(user, key, TxType.BUY_IN, -amount, matchId);
    }

    @Transactional
    public CoinLedgerEntry settlePot(String matchId, long winnerUserId, int seatCount) {
        String key = "POT_PAYOUT:" + matchId;
        Optional<CoinLedgerEntry> done = ledger.findByIdempotencyKey(key);
        if (done.isPresent()) return done.get();

        List<CoinLedgerEntry> buyIns = ledger.findByRefIdAndTxType(matchId, TxType.BUY_IN);
        if (buyIns.isEmpty()) throw new LedgerException("no buy-ins for match " + matchId);
        if (buyIns.stream().noneMatch(e -> e.getUserId() == winnerUserId))
            throw new LedgerException("winner did not buy in");

        // Lock winner only: pot is derived from immutable BUY_IN rows, losers' balances are untouched.
        User winner = users.lockById(winnerUserId).orElseThrow(() -> new LedgerException("user not found"));
        done = ledger.findByIdempotencyKey(key);
        if (done.isPresent()) return done.get();

        long pot = buyIns.stream().mapToLong(e -> -e.getAmount()).sum();
        long burn = Math.multiplyExact(pot, BURN_PERCENT) / 100;
        long payout = pot - burn;

        CoinLedgerEntry entry = post(winner, key, TxType.POT_PAYOUT, payout, matchId);

        Instant now = Instant.now();
        buyIns.stream().sorted(Comparator.comparingLong(CoinLedgerEntry::getUserId)).forEach(b -> history.save(
                MatchHistory.builder()
                        .matchId(matchId)
                        .userId(b.getUserId())
                        .seatCount((short) seatCount)
                        .buyIn(-b.getAmount())
                        .potTotal(pot)
                        .burnAmount(burn)
                        .payout(b.getUserId() == winnerUserId ? payout : 0)
                        .winner(b.getUserId() == winnerUserId)
                        .finishedAt(now)
                        .build()));
        return entry;
    }

    @Transactional
    public CoinLedgerEntry creditIap(long userId, IapPlatform platform, String transactionId,
                                     String productId, long coins, String rawPayloadJson) {
        requirePositive(coins);
        String key = "IAP:" + platform + ":" + transactionId;
        Optional<CoinLedgerEntry> done = ledger.findByIdempotencyKey(key);
        if (done.isPresent()) return assertOwner(done.get(), userId);

        User user = users.lockById(userId).orElseThrow(() -> new LedgerException("user not found"));
        done = ledger.findByIdempotencyKey(key);
        if (done.isPresent()) return assertOwner(done.get(), userId);
        if (receipts.existsByPlatformAndTransactionId(platform, transactionId))
            throw new LedgerException("receipt already redeemed");

        CoinLedgerEntry entry = post(user, key, TxType.IAP_CREDIT, coins, platform + ":" + transactionId);
        receipts.save(IapReceipt.builder()
                .userId(userId)
                .platform(platform)
                .transactionId(transactionId)
                .productId(productId)
                .coinsGranted(coins)
                .status(IapStatus.CREDITED)
                .rawPayload(rawPayloadJson)
                .ledgerId(entry.getId())
                .verifiedAt(Instant.now())
                .build());
        return entry;
    }

    @Transactional
    public CoinLedgerEntry creditDevTopup(long userId, String bundleId, long coins, String requestId) {
        requirePositive(coins);
        String key = "DEV_TOPUP:" + userId + ":" + requestId;
        Optional<CoinLedgerEntry> done = ledger.findByIdempotencyKey(key);
        if (done.isPresent()) return done.get();

        User user = users.lockById(userId).orElseThrow(() -> new LedgerException("user not found"));
        done = ledger.findByIdempotencyKey(key);
        if (done.isPresent()) return done.get();

        return post(user, key, TxType.DEV_TOPUP, coins, bundleId);
    }

    private CoinLedgerEntry post(User user, String key, TxType type, long delta, String refId) {
        long newBalance = Math.addExact(user.getCoinBalance(), delta);
        if (newBalance < 0) throw new InsufficientCoinsException(user.getCoinBalance(), -delta);
        user.setCoinBalance(newBalance);
        user.setUpdatedAt(Instant.now());
        return ledger.saveAndFlush(CoinLedgerEntry.builder()
                .userId(user.getId())
                .idempotencyKey(key)
                .txType(type)
                .amount(delta)
                .balanceAfter(newBalance)
                .refId(refId)
                .createdAt(Instant.now())
                .build());
    }

    private static CoinLedgerEntry assertOwner(CoinLedgerEntry e, long userId) {
        if (e.getUserId() != userId) throw new LedgerException("receipt belongs to another user");
        return e;
    }

    private static void requirePositive(long v) {
        if (v <= 0) throw new LedgerException("amount must be positive");
    }

    public enum TxType { BUY_IN, POT_PAYOUT, IAP_CREDIT, AD_REWARD, DAILY_BONUS, REFUND, DEV_TOPUP }

    public enum IapPlatform { GOOGLE_PLAY, APP_STORE }

    public enum IapStatus { CREDITED, REFUNDED, REVOKED }

    public static class LedgerException extends RuntimeException {
        public LedgerException(String msg) { super(msg); }
    }

    public static class InsufficientCoinsException extends LedgerException {
        public InsufficientCoinsException(long balance, long required) {
            super("insufficient coins: balance=" + balance + " required=" + required);
        }
    }

    @Entity(name = "LedgerUser")
    @Table(name = "users")
    @Getter @Setter @Builder @NoArgsConstructor @AllArgsConstructor
    public static class User {
        @Id @GeneratedValue(strategy = GenerationType.IDENTITY)
        private Long id;
        private String externalId;
        private String displayName;
        private long coinBalance;
        private Instant createdAt;
        private Instant updatedAt;
    }

    @Entity(name = "CoinLedgerEntry")
    @Immutable
    @Table(name = "coin_ledger")
    @Getter @Builder @NoArgsConstructor @AllArgsConstructor
    public static class CoinLedgerEntry {
        @Id @GeneratedValue(strategy = GenerationType.IDENTITY)
        private Long id;
        private long userId;
        private String idempotencyKey;
        @Enumerated(EnumType.STRING)
        private TxType txType;
        private long amount;
        private long balanceAfter;
        private String refId;
        private Instant createdAt;
    }

    @Entity(name = "IapReceipt")
    @Table(name = "iap_receipts")
    @Getter @Setter @Builder @NoArgsConstructor @AllArgsConstructor
    public static class IapReceipt {
        @Id @GeneratedValue(strategy = GenerationType.IDENTITY)
        private Long id;
        private long userId;
        @Enumerated(EnumType.STRING)
        private IapPlatform platform;
        private String transactionId;
        private String productId;
        private long coinsGranted;
        @Enumerated(EnumType.STRING)
        private IapStatus status;
        @JdbcTypeCode(SqlTypes.JSON)
        private String rawPayload;
        private long ledgerId;
        private Instant verifiedAt;
    }

    @Entity(name = "MatchHistory")
    @Table(name = "match_history")
    @Getter @Setter @Builder @NoArgsConstructor @AllArgsConstructor
    public static class MatchHistory {
        @Id @GeneratedValue(strategy = GenerationType.IDENTITY)
        private Long id;
        private String matchId;
        private long userId;
        private short seatCount;
        private long buyIn;
        private long potTotal;
        private long burnAmount;
        private long payout;
        @Column(name = "is_winner")
        private boolean winner;
        private Instant finishedAt;
    }

    public interface UserRepository extends JpaRepository<User, Long> {
        @Lock(LockModeType.PESSIMISTIC_WRITE)
        @QueryHints(@QueryHint(name = "jakarta.persistence.lock.timeout", value = "3000"))
        @Query("select u from LedgerUser u where u.id = :id")
        Optional<User> lockById(@Param("id") long id);
    }

    public interface CoinLedgerRepository extends JpaRepository<CoinLedgerEntry, Long> {
        Optional<CoinLedgerEntry> findByIdempotencyKey(String idempotencyKey);
        List<CoinLedgerEntry> findByRefIdAndTxType(String refId, TxType txType);
    }

    public interface IapReceiptRepository extends JpaRepository<IapReceipt, Long> {
        boolean existsByPlatformAndTransactionId(IapPlatform platform, String transactionId);
    }

    public interface MatchHistoryRepository extends JpaRepository<MatchHistory, Long> {}
}
