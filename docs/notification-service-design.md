# Notification Service System Design

## 1. Executive Summary & Scale
This document specifies the system architecture for a high-throughput, multi-channel notification platform handling **10+ million notifications per day** (~115 notifications/sec average, peaking at 2,000+ req/sec during marketing blasts). The design guarantees zero message loss (at-least-once delivery with idempotency), sub-second latency for transactional messages, and automatic failover across third-party delivery providers.

---

## 2. Architecture Diagram

[ Internal Services / API Consumers ]│▼┌─────────────────┐│   API Gateway   │ (Auth, Rate Limiting, Validation)└────────┬────────┘│▼┌─────────────────┐       ┌───────────────────────────┐│  Notification   │ ───►  │  User Preference Service  │ (Opt-outs, Channels, Quiet Hours)│  Core Service   │       └───────────────────────────┘└────────┬────────┘│ (Idempotency Lock via Redis)▼┌──────────────────────────┐│  Distributed Message Bus │ (Apache Kafka / RabbitMQ)├──────────────────────────┤│  Transactional Queue     │ ──► High Priority / Real-time│  Bulk Marketing Queue    │ ──► Throttled / Batch└─────────────┬────────────┘│▼┌──────────────────────────┐│   Provider Worker Pool   │ (Auto-scaling Consumers)├──────────────────────────┤│  Email Workers (SES/SG)  ││  SMS Workers (Twilio/AT) ││  Push Workers (FCM/APNs) │└─────────────┬────────────┘│▼┌──────────────────────────┐│ Audit Log & Delivery DB  │ (PostgreSQL + Dead Letter Queue)└──────────────────────────┘
---

## 3. Core Components & Data Stores

* **API Gateway & Core Service**: Validates requests, generates deterministic idempotency keys, and evaluates user notification preferences.
* **User Preference Service**: Caches user opt-outs, preferred channels, and timezone quiet hours (e.g., suppressing marketing SMS between 10 PM and 7 AM local time) in Redis with PostgreSQL fallback.
* **Message Broker (Kafka / RabbitMQ)**: Decouples ingestion from execution. Uses separate partitions for transactional traffic (password resets, OTPs) vs. bulk marketing blasts to prevent head-of-line blocking.
* **Provider Workers**: Stateless consumer workers running circuit-breaker resilience policies to dispatch payloads to third-party APIs (e.g., SendGrid, AWS SES, Twilio, FCM, APNs).
* **Data Storage**:
  * **Redis**: Provides distributed locks, 24-hour TTL idempotency key tracking, and preference caching.
  * **PostgreSQL**: Stores persistent notification history, attempt logs, and delivery states (`PENDING`, `SENT`, `DELIVERED`, `FAILED`).

---

## 4. Key Architectural Considerations

* **At-Least-Once Delivery & Deduplication**:
  Every request generates a unique `idempotency_key` calculated as `SHA256(user_id + notification_type + payload_hash + rounded_time_window)`. Redis `SETNX` checks prevent duplicate processing. Workers commit message offsets only after vendor receipt confirmation or routing to a Dead Letter Queue (DLQ).
* **Traffic Prioritization**:
  Transactional tasks bypass bulk queues entirely via dedicated worker capacity. Bulk traffic is dynamically throttled to match vendor rate limits without impacting core transactions.
* **Provider Resilience & Failover**:
  External calls use Polly circuit breakers. If a primary provider (e.g., SendGrid) returns 5xx errors or hits rate limits, traffic seamlessly switches to a secondary backup provider (e.g., AWS SES).
* **Quiet Hours Deferred Queue**:
  Bulk messages triggered during quiet hours are moved to a scheduled delayed queue and dispatched when the user's local active window resumes.

---

## 5. Major Tradeoffs

* **Eventual Consistency for Status Tracking**: Delivery status logs are written asynchronously via stream processing to protect PostgreSQL from database lock contention during high-volume spikes.
