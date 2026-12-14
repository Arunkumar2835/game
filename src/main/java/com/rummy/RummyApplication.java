package com.rummy;

import org.springframework.boot.SpringApplication;
import org.springframework.boot.autoconfigure.SpringBootApplication;
import org.springframework.boot.autoconfigure.domain.EntityScan;
import org.springframework.data.jpa.repository.config.EnableJpaRepositories;
import org.springframework.scheduling.annotation.EnableScheduling;

@SpringBootApplication(scanBasePackages = {"com.rummy", "com.socialrummy.economy"})
@EnableScheduling
@EntityScan("com.socialrummy.economy")
// Ledger repositories are nested interfaces inside CoinLedgerService.
@EnableJpaRepositories(basePackages = "com.socialrummy.economy", considerNestedRepositories = true)
public class RummyApplication {

    public static void main(String[] args) {
        SpringApplication.run(RummyApplication.class, args);
    }
}
