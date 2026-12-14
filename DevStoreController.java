package com.socialrummy.economy;

import com.socialrummy.economy.CoinLedgerService.CoinLedgerEntry;
import com.socialrummy.economy.CoinLedgerService.LedgerException;
import jakarta.validation.Valid;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Positive;
import jakarta.validation.constraints.Size;
import lombok.Builder;
import lombok.Data;
import lombok.Getter;
import lombok.RequiredArgsConstructor;
import org.springframework.context.annotation.Profile;
import org.springframework.http.HttpStatus;
import org.springframework.http.ResponseEntity;
import org.springframework.web.bind.annotation.*;

import java.util.Map;
import java.util.UUID;

@Profile("!prod")
@RestController
@RequestMapping("/api/dev/coins")
@RequiredArgsConstructor
public class DevStoreController {

    private final CoinLedgerService coinLedger;

    @Getter
    @RequiredArgsConstructor
    public enum Bundle {
        PACK_10K(10_000L),
        PACK_50K(50_000L),
        PACK_200K(200_000L);

        private final long coins;
    }

    @Data
    public static class AddCoinsRequest {
        @NotNull @Positive
        private Long userId;
        @NotNull
        private Bundle bundleId;
        @Size(max = 64)
        private String requestId;
    }

    @Data
    @Builder
    public static class AddCoinsResponse {
        private long userId;
        private Bundle bundleId;
        private long credited;
        private long balance;
        private long ledgerId;
    }

    @PostMapping("/add")
    public AddCoinsResponse add(@Valid @RequestBody AddCoinsRequest req) {
        String requestId = req.getRequestId() != null && !req.getRequestId().isBlank()
                ? req.getRequestId()
                : UUID.randomUUID().toString();
        CoinLedgerEntry entry = coinLedger.creditDevTopup(
                req.getUserId(), req.getBundleId().name(), req.getBundleId().getCoins(), requestId);
        return AddCoinsResponse.builder()
                .userId(entry.getUserId())
                .bundleId(req.getBundleId())
                .credited(entry.getAmount())
                .balance(entry.getBalanceAfter())
                .ledgerId(entry.getId())
                .build();
    }

    @ExceptionHandler(LedgerException.class)
    public ResponseEntity<Map<String, String>> onLedgerError(LedgerException e) {
        HttpStatus status = "user not found".equals(e.getMessage()) ? HttpStatus.NOT_FOUND : HttpStatus.BAD_REQUEST;
        return ResponseEntity.status(status).body(Map.of("error", e.getMessage()));
    }
}
