# Payment Gateway (.NET)

[![CI](https://github.com/xiaoliangvv/payment-gateway-challenge-dotnet/actions/workflows/ci.yml/badge.svg)](https://github.com/xiaoliangvv/payment-gateway-challenge-dotnet/actions/workflows/ci.yml)

ASP.NET Core 8 Web API implementation for the Checkout.com Payment Gateway challenge.

- [Running Locally](#running-locally)
- [API Overview](#api-overview)
- [Architecture](#architecture)
- [Configuration & Observability](#configuration--observability)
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

## Architecture

The gateway follows a clean layered design with explicit dependency boundaries (`Controller -> Service -> Validator / IBankClient / Repository`), packaged alongside the Mountebank bank simulator in Docker Compose.

![Payment Gateway Architecture](docs/architecture.drawio.svg)

### Key Components

- `Controllers/PaymentsController.cs` — HTTP routing, status code mapping, and DTO responses.
- `Services/PaymentService.cs` — Orchestrates validation, bank calls, and repository persistence.
- `Validation/PaymentValidator.cs` & `Validation/ValidationErrorCodes.cs` — Validates card number, expiry month/year (via injected `TimeProvider`), currency, amount, and CVV, returning structured `ValidationError(Field, Code, Message)` items.
- `Clients/IBankClient.cs`, `Clients/BankSimulatorClient.cs` & `Clients/BankSimulatorOptions.cs` — Acquiring bank abstraction, typed `HttpClient` communicating with `POST /payments` on the Mountebank bank simulator, and startup-validated options.
- `Repositories/PaymentsRepository.cs` — Thread-safe in-memory `ConcurrentDictionary<Guid, Payment>` repository.
- `Middleware/CorrelationIdMiddleware.cs` — Propagates or generates `X-Correlation-Id` across response headers and log scopes.
- `Observability/PaymentMetrics.cs` — Native .NET 8 `Meter` instruments for payment outcomes and bank latency.

## Configuration & Observability

### Configuration (`BankSimulatorOptions`)

Bound from the `BankSimulator` section in `appsettings.json` (overridable via environment variables) and validated fail-fast at startup (`ValidateDataAnnotations()` + absolute HTTP/HTTPS URI check + `ValidateOnStart()`):

| Key | Environment Variable | Default | Validation |
| --- | --- | --- | --- |
| `BankSimulator:BaseUrl` | `BankSimulator__BaseUrl` | `http://localhost:8080/` | Required; valid absolute `http`/`https` URI. |
| `BankSimulator:TimeoutSeconds` | `BankSimulator__TimeoutSeconds` | `10` | Integer in range `1`–`300`. |

### Observability

- **Structured logs & correlation** (`Logging:Console:IncludeScopes: true` attaches `X-Correlation-Id` to every entry; full card numbers and CVVs are never logged):
  - **Payment outcomes** (`Information`): `PaymentId`, `Status` (`Authorized` / `Declined`), `Amount`, and `Currency`.
  - **Validation rejections** (`Warning`): rejected `ErrorCount`.
  - **Missing payment lookups** (`Warning`): `PaymentId` on `404 Not Found`.
  - **Acquiring bank calls** (`Information` / `Warning` / `Error`): HTTP status code, authorization result, elapsed `ms`, and timeout/network/invalid-payload failures.
- **Metrics (`PaymentGateway.Api` meter)**:
  - `payments.processed` (Counter, tag `outcome`: `authorized`, `declined`, `rejected`, `bank_unavailable`)
  - `bank.request.duration` (Histogram in `ms`, tag `result`: `success`, `http_error`, `timeout`, `network_error`, `invalid_response`)
  - Inspect locally with `dotnet-counters monitor -n PaymentGateway.Api --counters PaymentGateway.Api`.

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
- **Security / Compliance awareness**: Full card numbers and CVVs are never stored, returned in responses, or written to logs.
- **Enum serialization**: `PaymentStatus` is serialized as string (`"Authorized"`, `"Declined"`, `"Rejected"`) via `JsonStringEnumConverter` rather than an integer.
- **Synchronous `200 OK` response for `POST /api/Payments`**: Treated as a synchronous payment processing command whose outcome may be `Authorized` or `Declined`, returning `200 OK` with the created payment `id` and final `status` (rather than `201 Created`, which can be ambiguous for a `Declined` payment).
- **Error contract separation (`400` vs `502`)**: Validation failures return `400 Bad Request` with `RejectedPaymentResponse` (`status: "Rejected"`, structured `errors: [{ field, code, message }]` with stable machine-readable error codes) to represent the domain `Rejected` state explicitly, while upstream bank unavailability/timeouts have no payment domain state and return standard RFC 7807 `ProblemDetails` (`502 Bad Gateway`). Model-binding/JSON parsing failures are sanitized into structured error codes (`INVALID_PAYLOAD` / `INVALID_FIELD_FORMAT`) so internal .NET/serializer type details are not exposed to callers.
- **Upstream bank failure**: When the bank simulator returns `503` or times out, the gateway returns `502 Bad Gateway` and does not store an incomplete transaction.

## Future Improvements

The current implementation is intentionally kept lightweight for the challenge scope. For a production payment gateway, the following evolutions would be prioritized:

- **Persistent storage**: Replace the in-memory `PaymentsRepository` test double with a relational database (e.g., PostgreSQL) for ACID transactions, unique idempotency constraints, multi-instance horizontal scaling, and financial reconciliation queries.
- **Idempotency**: Support an `Idempotency-Key` header persisted alongside request hashes and responses to prevent duplicate charges on client retries or network timeouts.
- **API versioning**: Introduce explicit API versioning (e.g., URL path `/api/v1/payments` or version header via `Asp.Versioning.Http`) with documented deprecation policies so contracts can evolve without breaking existing merchant integrations (the current `/api/Payments` route preserves the starter template contract).
- **Security & multi-tenant isolation**: Add merchant authentication/authorization (API keys or OAuth 2.0 JWT) with strict `MerchantId` scoping so merchants can only retrieve their own payments, plus rate limiting and card tokenization/vaulting to further reduce PCI-DSS scope.
- **Resilience & bank routing**: Add timeout and circuit-breaker policies around `IBankClient` (e.g., via `Microsoft.Extensions.Http.Resilience` / Polly) while avoiding blind retries on non-idempotent `POST` payment requests, and extend `IBankClient` to support multi-acquirer routing.
- **Observability & operations**: Export the existing `PaymentGateway.Api` `Meter` (`payments.processed`, `bank.request.duration`) and ASP.NET Core traces/logs via OpenTelemetry (OTLP/Prometheus) to a centralized backend, and split `/health` into `/health/live` and `/health/ready` (checking downstream dependencies) for Kubernetes probes.
- **CI/CD quality gates**: Extend the existing GitHub Actions CI workflow (`.github/workflows/ci.yml` — restore, Release build, unit/integration tests, and Docker build) with a staging deployment and `Category=E2E` smoke gate (`PaymentGateway__BaseUrl`) before promoting to production.