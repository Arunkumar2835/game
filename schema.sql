CREATE TABLE users (
    id              BIGSERIAL PRIMARY KEY,
    external_id     VARCHAR(64)  NOT NULL UNIQUE,
    display_name    VARCHAR(32)  NOT NULL,
    coin_balance    BIGINT       NOT NULL DEFAULT 0 CHECK (coin_balance >= 0),
    created_at      TIMESTAMPTZ  NOT NULL DEFAULT now(),
    updated_at      TIMESTAMPTZ  NOT NULL DEFAULT now()
);

CREATE TABLE coin_ledger (
    id               BIGSERIAL PRIMARY KEY,
    user_id          BIGINT       NOT NULL REFERENCES users (id),
    idempotency_key  VARCHAR(128) NOT NULL UNIQUE,
    tx_type          VARCHAR(24)  NOT NULL CHECK (tx_type IN
                       ('BUY_IN', 'POT_PAYOUT', 'IAP_CREDIT', 'AD_REWARD', 'DAILY_BONUS', 'REFUND', 'DEV_TOPUP')),
    amount           BIGINT       NOT NULL CHECK (amount <> 0),
    balance_after    BIGINT       NOT NULL CHECK (balance_after >= 0),
    ref_id           VARCHAR(128),
    created_at       TIMESTAMPTZ  NOT NULL DEFAULT now()
);

CREATE INDEX idx_coin_ledger_user_created ON coin_ledger (user_id, created_at DESC);
CREATE INDEX idx_coin_ledger_ref ON coin_ledger (ref_id, tx_type);

CREATE OR REPLACE FUNCTION coin_ledger_append_only() RETURNS trigger AS $$
BEGIN
    RAISE EXCEPTION 'coin_ledger is append-only';
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_coin_ledger_no_update
    BEFORE UPDATE OR DELETE ON coin_ledger
    FOR EACH ROW EXECUTE FUNCTION coin_ledger_append_only();

CREATE TRIGGER trg_coin_ledger_no_truncate
    BEFORE TRUNCATE ON coin_ledger
    FOR EACH STATEMENT EXECUTE FUNCTION coin_ledger_append_only();

CREATE TABLE iap_receipts (
    id               BIGSERIAL PRIMARY KEY,
    user_id          BIGINT       NOT NULL REFERENCES users (id),
    platform         VARCHAR(16)  NOT NULL CHECK (platform IN ('GOOGLE_PLAY', 'APP_STORE')),
    transaction_id   VARCHAR(256) NOT NULL,
    product_id       VARCHAR(128) NOT NULL,
    coins_granted    BIGINT       NOT NULL CHECK (coins_granted > 0),
    status           VARCHAR(16)  NOT NULL CHECK (status IN ('CREDITED', 'REFUNDED', 'REVOKED')),
    raw_payload      JSONB,
    ledger_id        BIGINT       NOT NULL REFERENCES coin_ledger (id),
    verified_at      TIMESTAMPTZ  NOT NULL DEFAULT now(),
    UNIQUE (platform, transaction_id)
);

CREATE INDEX idx_iap_receipts_user ON iap_receipts (user_id, verified_at DESC);

CREATE TABLE match_history (
    id              BIGSERIAL PRIMARY KEY,
    match_id        VARCHAR(64)  NOT NULL,
    user_id         BIGINT       NOT NULL REFERENCES users (id),
    seat_count      SMALLINT     NOT NULL CHECK (seat_count IN (2, 6)),
    buy_in          BIGINT       NOT NULL CHECK (buy_in > 0),
    pot_total       BIGINT       NOT NULL CHECK (pot_total >= 0),
    burn_amount     BIGINT       NOT NULL CHECK (burn_amount >= 0),
    payout          BIGINT       NOT NULL DEFAULT 0 CHECK (payout >= 0),
    is_winner       BOOLEAN      NOT NULL,
    finished_at     TIMESTAMPTZ  NOT NULL DEFAULT now(),
    UNIQUE (match_id, user_id)
);

CREATE INDEX idx_match_history_user ON match_history (user_id, finished_at DESC);

-- Bot accounts (rummy.bot.user-ids=901,902,903,904,905). Seeded through the append-only ledger so balance_after matches.
INSERT INTO users (id, external_id, display_name, coin_balance) VALUES
    (901, 'bot:901', 'Bot Aarav', 1000000),
    (902, 'bot:902', 'Bot Diya',  1000000),
    (903, 'bot:903', 'Bot Kabir', 1000000),
    (904, 'bot:904', 'Bot Meera', 1000000),
    (905, 'bot:905', 'Bot Rohan', 1000000)
ON CONFLICT (id) DO NOTHING;

INSERT INTO coin_ledger (user_id, idempotency_key, tx_type, amount, balance_after, ref_id)
SELECT u.id, 'bot-seed:' || u.id, 'DEV_TOPUP', 1000000, 1000000, 'BOT_SEED'
FROM users u
WHERE u.external_id IN ('bot:901', 'bot:902', 'bot:903', 'bot:904', 'bot:905')
ON CONFLICT (idempotency_key) DO NOTHING;

-- Explicit ids bypass BIGSERIAL; move the sequence past them so real signups don't collide.
SELECT setval(pg_get_serial_sequence('users', 'id'), GREATEST((SELECT MAX(id) FROM users), 905));
