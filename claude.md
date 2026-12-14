# Project: Social Rummy (Phase 1 - Android & iOS)
## Core Rules
- Economy: Closed-loop virtual coins ONLY (IAP + Rewarded Ads + Daily Bonus). NO real-money cashouts, NO P2P coin transfers.
- Game Mode: 13-card Indian Points Rummy (2 & 6 seats, 2 decks + printed jokers, wild joker selected per deal).
- Stack:
  - Backend: Java 17, Spring Boot 3, Spring WebSockets (STOMP/Netty), Redis (live room state/timers), PostgreSQL (users, append-only coin ledger).
  - Mobile Client: Unity (C#) targeting Android (.aab) & iOS (.ipa), Google Play Billing & Apple StoreKit 2.
- Security: Server-authoritative state. Never send undealt deck or opponents' hands to clients. Validate all melds/declares on server.

## Project Layout (do not move files)
- Backend (standard Maven/Gradle src/ layout):
  - `src/main/java/com/rummy/engine/` (Card.java, DeckService.java, MeldValidator.java; pure Java, no Spring)
  - `src/main/java/com/rummy/game/` (GameRoomService.java, GameRoomState.java, WsEvents.java)
  - `src/test/java/com/rummy/engine/` (MeldValidatorTest.java)
- Coin ledger (package `com.socialrummy.economy`, currently at repo root):
  - `CoinLedgerService.java`
  - `DevStoreController.java` (`@Profile("!prod")`)
  - `schema.sql`
- Unity client: `unity-client/Assets/Scripts/` (StompRummyClient.cs, HandManager.cs, DevCoinStoreUI.cs)

## Output & Token Discipline
- Output code and file paths ONLY. Zero prose intros, summaries, or post-code explanations.
- Omit boilerplate getters/setters (use Lombok `@Data`/`@Builder`).
- Never reprint unchanged files; output unified diffs or modified methods only.
- Keep comments minimal (only for non-obvious game rule edge cases).
