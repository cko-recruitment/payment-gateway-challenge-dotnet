# Payment Gateway (.NET)

[![CI](https://github.com/xiaoliangvv/payment-gateway-challenge-dotnet/actions/workflows/ci.yml/badge.svg)](https://github.com/xiaoliangvv/payment-gateway-challenge-dotnet/actions/workflows/ci.yml)

ASP.NET Core 8 Web API implementation for the Checkout.com Payment Gateway challenge.

- [Running Locally](#running-locally)
- [API Overview](#api-overview)
- [Configuration & Observability](#configuration--observability)
- [Architecture](#architecture)
- [Testing Strategy](#testing-strategy)
- [Key Design Decisions & Assumptions](#key-design-decisions--assumptions)
- [Future Improvements](#future-improvements)

## Running Locally

### Option A: Run everything with Docker Compose (Recommended)

```bash
docker compose up -d --build
```
The API is available at `http://localhost:5067` (Swagger UI at `http://localhost:5067/swagger`, health check at `http://localhost:5067/health`), connected to the bank simulator over the Docker network.

### Option B: Run the API locally with .NET SDK

1. Start the bank simulator:
   ```bash
   docker compose up -d bank_simulator
   ```
2. Run the API:
   ```bash
   dotnet run --project src/PaymentGateway.Api
   ```
   Swagger UI is available at `https://localhost:7092/swagger` (`http://localhost:5067` redirects to HTTPS locally).

## API Overview

| Endpoint | Responses | Description |
| --- | --- | --- |
| `POST /api/Payments` | `200`, `400`, `502` | Validates the request, calls the acquiring bank simulator, persists masked payment details, and returns the result (`Authorized` / `Declined` / `Rejected`). |
| `GET /api/Payments/{id}` | `200`, `404` | Retrieves a previously processed payment by its GUID (masked card last 4 digits). |
| `GET /health` | `200` | Liveness/readiness health check (`Healthy`). |

See **[Full API Reference (`docs/api.md`)](docs/api.md)** for request/response schemas, JSON examples, the complete `ValidationErrorCodes` table, and `curl` commands.

## Configuration & Observability

### Configuration (`BankSimulatorOptions`)

Bound from the `BankSimulator` section in `appsettings.json` (overridable via environment variables) and validated fail-fast at startup (`ValidateDataAnnotations()` + absolute HTTP/HTTPS URI check + `ValidateOnStart()`):

| Key | Environment Variable | Default | Validation |
| --- | --- | --- | --- |
| `BankSimulator:BaseUrl` | `BankSimulator__BaseUrl` | `http://localhost:8080/` | Required; valid absolute `http`/`https` URI. |
| `BankSimulator:TimeoutSeconds` | `BankSimulator__TimeoutSeconds` | `10` | Integer in range `1`–`300`. |

### Observability

- **Health checks**: `GET /health` via ASP.NET Core `AddHealthChecks()`.
- **Correlation ID**: `CorrelationIdMiddleware` propagates or generates `X-Correlation-Id` in response headers and attaches it to structured log scopes (`Logging:Console:IncludeScopes: true`).
- **Structured logging (PCI-safe)**: Logs payment outcomes, validation rejection counts, `404` lookups, and acquiring bank HTTP status/latency (`Stopwatch`) without ever logging full card numbers or CVVs.
- **Metrics**: Native .NET 8 `System.Diagnostics.Metrics.Meter` (`PaymentGateway.Api`) via `PaymentMetrics`:
  - `payments.processed` (Counter, tagged by `outcome`: `authorized`, `declined`, `rejected`, `bank_unavailable`)
  - `bank.request.duration` (Histogram in `ms`, tagged by `result`: `success`, `http_error`, `timeout`, `network_error`, `invalid_response`)

## Architecture

- `Controllers/PaymentsController.cs` — HTTP routing, status code mapping, and DTO responses.
- `Services/PaymentService.cs` — Orchestrates validation, bank calls, and repository persistence.
- `Validation/PaymentValidator.cs` & `Validation/ValidationErrorCodes.cs` — Validates card number, expiry month/year (via injected `TimeProvider`), currency, amount, and CVV, returning structured `ValidationError(Field, Code, Message)` items.
- `Clients/IBankClient.cs`, `Clients/BankSimulatorClient.cs` & `Clients/BankSimulatorOptions.cs` — Acquiring bank abstraction, typed `HttpClient` communicating with `POST /payments` on the Mountebank bank simulator, and startup-validated options.
- `Repositories/PaymentsRepository.cs` — Thread-safe in-memory `ConcurrentDictionary<Guid, Payment>` repository.
- `Middleware/CorrelationIdMiddleware.cs` — Propagates or generates `X-Correlation-Id` across response headers and log scopes.
- `Observability/PaymentMetrics.cs` — Native .NET 8 `Meter` instruments for payment outcomes and bank latency.

### C4 Container View

```mermaid
C4Container
    title Container Diagram - Payment Gateway

    Person(merchant, "Merchant / Swagger UI", "Calls payment APIs")

    System_Boundary(pg, "Payment Gateway System (Docker Compose)") {
        Container(api, "PaymentGateway.Api", "ASP.NET Core 8 Web API (Docker :8080 -> :5067)", "Exposes POST/GET /api/Payments & /health, validates requests, and orchestrates payment flow")
        ContainerDb(store, "In-Memory Payment Store", "ConcurrentDictionary", "Test double repository storing masked Payment records in process memory")
        Container(bank, "Bank Simulator", "Mountebank (Docker :8080)", "Simulates acquiring bank POST /payments responses")
    }

    Rel(merchant, api, "POST /api/Payments, GET /api/Payments/{id}", "HTTP/HTTPS / JSON")
    Rel(api, store, "Reads & writes masked Payment records", "In-Process")
    Rel(api, bank, "POST /payments", "HTTP / JSON (snake_case)")
```

### C4 Component View (`PaymentGateway.Api`)

```mermaid
C4Component
    title Component Diagram - PaymentGateway.Api

    Person(merchant, "Merchant")

    Container_Boundary(api, "PaymentGateway.Api") {
        Component(controller, "PaymentsController", "ASP.NET Core Controller", "Handles HTTP routing, status codes (200/400/404/502), and DTO serialization")
        Component(service, "PaymentService", "IPaymentService", "Orchestrates validation, bank call, masking (last 4 digits), and persistence")
        Component(validator, "PaymentValidator", "IPaymentValidator", "Validates card number, expiry (via TimeProvider), 3 currencies, amount, and CVV")
        Component(bankClient, "BankSimulatorClient", "IBankClient (Typed HttpClient)", "Maps snake_case payload and handles HTTP errors/timeouts")
        ComponentDb(repo, "PaymentsRepository", "IPaymentsRepository", "Thread-safe ConcurrentDictionary storing immutable Payment records")
    }

    System_Ext(bank, "Bank Simulator", "Mountebank :8080")

    Rel(merchant, controller, "Calls API", "HTTP/HTTPS / JSON")
    Rel(controller, service, "Delegates business logic")
    Rel(service, validator, "1. Validates request")
    Rel(service, bankClient, "2. Requests authorization")
    Rel(bankClient, bank, "POST /payments", "HTTP / JSON")
    Rel(service, repo, "3. Saves & queries Payment")
```

## Testing Strategy

| Layer | Scope | Requires Docker? | Command |
| --- | --- | --- | --- |
| **Unit Tests** | `PaymentValidator` (with `FakeTimeProvider`), `PaymentService`, `BankSimulatorClient` (HTTP errors, timeouts, caller cancellation, metrics), `PaymentsRepository` (thread safety). | No | `dotnet test --filter "Category!=E2E"` |
| **In-Process Integration** | Full ASP.NET Core pipeline via `WebApplicationFactory` (routing, strict JSON, structured error codes, PCI masking, `/health`, `X-Correlation-Id`, metrics, fail-fast options validation). | No | `dotnet test --filter "Category!=E2E"` |
| **Live E2E Tests** | Real HTTP calls against running API + Mountebank bank simulator (`Authorized`, `Declined`, `Rejected`, `502 Bad Gateway`). Override URL via `PaymentGateway__BaseUrl`. | Yes | `dotnet test --filter "Category=E2E"` |

GitHub Actions CI (`.github/workflows/ci.yml`) automatically runs restore, Release build, all non-E2E tests, and `docker build` on every push and pull request.

## Key Design Decisions & Assumptions

- **Supported currencies**: Validates against 3 uppercase ISO 4217 currency codes: `GBP`, `USD`, and `EUR`.
- **Expiry date**: A card expiring in the current month and year is considered valid through the end of that month (`(year > now.Year) || (year == now.Year && month >= now.Month)`).
- **Amount**: Must be a positive integer (`> 0`) in the minor currency unit; zero and negative amounts are rejected.
- **Card number & CVV types**: Stored/accepted as `string` rather than `int` to avoid integer overflow and preserve leading zeros (e.g., `CardNumberLastFour = "0015"`, `Cvv = "012"`).
- **Security / PCI-DSS awareness**: Full card numbers and CVVs are never stored, returned in responses, or written to logs.
- **Enum serialization**: `PaymentStatus` is serialized as string (`"Authorized"`, `"Declined"`, `"Rejected"`) via `JsonStringEnumConverter`.
- **Synchronous `200 OK` response for `POST /api/Payments`**: Treated as a synchronous payment processing command whose outcome may be `Authorized` or `Declined`, returning `200 OK` with the created payment `id` and final `status` (rather than `201 Created`, which can be ambiguous for a `Declined` payment).
- **Error contract separation (`400` vs `502`)**: Validation failures return `400 Bad Request` with `RejectedPaymentResponse` (`status: "Rejected"`, structured `errors: [{ field, code, message }]` with stable machine-readable error codes) to represent the domain `Rejected` state explicitly, while upstream bank unavailability/timeouts have no payment domain state and return standard RFC 7807 `ProblemDetails` (`502 Bad Gateway`). Model-binding/JSON parsing failures are sanitized into structured error codes (`INVALID_PAYLOAD` / `INVALID_FIELD_FORMAT`) so internal .NET/serializer type details are not exposed to callers.
- **Upstream bank failure**: When the bank simulator returns `503` or times out, the gateway returns `502 Bad Gateway` and does not store an incomplete transaction.

## Future Improvements

The current implementation is intentionally kept lightweight for the challenge scope. For a production payment gateway, the following evolutions would be prioritized:

- **Persistent storage**: Replace the in-memory `PaymentsRepository` test double with a relational database (e.g., PostgreSQL) for ACID transactions, unique idempotency constraints, multi-instance horizontal scaling, and financial reconciliation queries.
- **Idempotency**: Support an `Idempotency-Key` header persisted alongside request hashes and responses to prevent duplicate charges on client retries or network timeouts.
- **Security & multi-tenant isolation**: Add merchant authentication/authorization (API keys or OAuth 2.0 JWT) with strict `MerchantId` scoping so merchants can only retrieve their own payments, plus rate limiting and card tokenization/vaulting to further reduce PCI-DSS scope.
- **Resilience & bank routing**: Add timeout and circuit-breaker policies around `IBankClient` (e.g., via `Microsoft.Extensions.Http.Resilience` / Polly) while avoiding blind retries on non-idempotent `POST` payment requests, and extend `IBankClient` to support multi-acquirer routing.
- **Observability & operations**: Export the existing `PaymentGateway.Api` `Meter` (`payments.processed`, `bank.request.duration`) and ASP.NET Core traces/logs via OpenTelemetry (OTLP/Prometheus) to a centralized backend, and split `/health` into `/health/live` and `/health/ready` (checking downstream dependencies) for Kubernetes probes.
- **CI/CD quality gates**: Extend the existing GitHub Actions CI workflow (`.github/workflows/ci.yml` — restore, Release build, unit/integration tests, and Docker build) with a staging deployment and `Category=E2E` smoke gate (`PaymentGateway__BaseUrl`) before promoting to production.