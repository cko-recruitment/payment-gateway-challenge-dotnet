
# Checkout.com — Payment Gateway Challenge

## Overview

A simplified payment gateway built using C# and ASP.NET Core .NET 8, implementing the requirements of the Checkout.com technical assessment.

The gateway acts as an intermediary between a merchant and an acquiring bank, providing:

- Payment submission and validation.
- Acquiring bank integration.
- Authorised, declined and rejected payment handling.
- Thread-safe payment persistence and retrieval.
- Bank failure and timeout handling.
- Structured logging.
- Sensitive data protection.

The implementation focuses on separation of responsibilities, maintainability, reliability and testability, whilst keeping the solution proportionate to the assessment requirements.

Original assessment: https://github.com/cko-recruitment/

## Getting Started

### Prerequisites

- .NET 8 SDK
- Docker and Docker Compose

### Running the Application

Start the supplied acquiring bank simulator:

```bash
docker compose up -d
```

Restore, build and run the application:

```bash
dotnet restore PaymentGateway.sln
dotnet build PaymentGateway.sln
dotnet run --project src/PaymentGateway.Api
```

The following endpoints are available using the default launch profile:

| Service | URL |
|---------|-----|
| Payment Gateway | https://localhost:7092 |
| Swagger | https://localhost:7092/swagger |
| Bank Simulator | http://localhost:8080 |

If required, trust the local HTTPS development certificate:

```bash
dotnet dev-certs https --trust
```

### Running the Tests

```bash
dotnet test PaymentGateway.sln
```

The automated tests do not require the bank simulator to be running.

## API Specification

| Method | Endpoint | Description |
|--------|----------|-------------|
| POST | `/api/payments` | Submit a payment |
| GET | `/api/payments/{id}` | Retrieve a processed payment |

### Submit a Payment

Example request:

```json
{
  "cardNumber": "1234567890124321",
  "expiryMonth": 12,
  "expiryYear": 2030,
  "currency": "GBP",
  "amount": 1000,
  "cvv": "123"
}
```

Example authorised response:

```json
{
  "id": "7e345ea2-bacf-4f7a-8589-93a40d255d41",
  "status": 0,
  "cardNumberLastFour": 4321,
  "expiryMonth": 12,
  "expiryYear": 2030,
  "currency": "GBP",
  "amount": 1000
}
```

Amounts are represented in integer minor units. For example, an amount of 1000 GBP represents £10.00.

### Payment Statuses

| Status | Value | Description |
|--------|-------|-------------|
| Authorized | 0 | Payment accepted by the acquiring bank |
| Declined | 1 | Payment declined by the acquiring bank |
| Rejected | 2 | Payment failed gateway validation |

### Response Codes

| HTTP Status | Description |
|-------------|-------------|
| 200 OK | Authorised, declined or successfully retrieved payment |
| 400 Bad Request | Invalid payment request |
| 404 Not Found | Payment not found |
| 502 Bad Gateway | Bank communication failure or invalid bank response |
| 504 Gateway Timeout | Acquiring bank request timed out |

Authorised and declined payments both return HTTP 200 because the gateway has successfully processed the request and received a valid bank outcome.

Technical failures are distinguished from payment declines, as the actual payment outcome may be unknown.

### Validation Rules

| Field | Requirement |
|-------|-------------|
| Card Number | 14–19 ASCII digits |
| Expiry Month | Between 1 and 12 |
| Expiry Date | Card must not have expired |
| Currency | GBP, USD or EUR |
| Amount | Positive integer |
| CVV | 3 or 4 ASCII digits |

Invalid payments are rejected before contacting the bank. Where payment-specific validation fails, errors are accumulated and returned together.

Example rejected response:

```json
{
  "status": 2,
  "errors": [
    "Invalid card number.",
    "Invalid CVV."
  ]
}
```

### Bank Simulator

The supplied simulator determines its response using the final digit of the card number.

| Final Digit | Bank Outcome | Gateway Response |
|-------------|--------------|------------------|
| 1, 3, 5, 7, 9 | Authorised | 200 |
| 2, 4, 6, 8 | Declined | 200 |
| 0 | Service unavailable | 502 |

Only synthetic card details should be used when testing the application.

## Solution Architecture

The application uses a layered architecture with clearly separated responsibilities.

```mermaid
flowchart TD
    Merchant["Merchant"]

    subgraph Gateway["Payment Gateway - ASP.NET Core .NET 8"]
        Controller["PaymentsController"]
        Service["PaymentService"]
        Validator["PaymentRequestValidationHelper"]
        Interface["IBankClient"]
        Client["BankClient"]
        Repository["PaymentsRepository"]
        Store[("ConcurrentDictionary")]
        Config["BankSettings / Options"]
        Logging["Structured Logging"]

        Controller -->|Process payment| Service
        Controller -->|Retrieve payment| Repository
        Service -->|Validate| Validator
        Service -->|Submit payment| Interface
        Interface -.->|Implemented by| Client
        Service -->|Persist outcome| Repository
        Repository --> Store
        Config -.-> Client
        Service -.-> Logging
        Client -.-> Logging
    end

    Bank["Acquiring Bank Simulator"]

    Merchant <-->|HTTP / JSON| Controller
    Client <-->|HTTP / JSON| Bank

    classDef external fill:#fff7ed,stroke:#d97706,color:#92400e
    classDef application fill:#eff6ff,stroke:#2563eb,color:#1e3a8a
    classDef component fill:#f0fdfa,stroke:#0d9488,color:#134e4a
    classDef infrastructure fill:#f8fafc,stroke:#64748b,color:#334155

    class Merchant,Bank external
    class Controller,Service application
    class Validator,Interface,Client,Repository,Store component
    class Config,Logging infrastructure
```

| Component | Responsibility |
|-----------|----------------|
| PaymentsController | HTTP endpoints and exception-to-response mapping |
| PaymentService | Payment processing and orchestration |
| PaymentRequestValidationHelper | Payment-specific validation rules |
| IBankClient / BankClient | External bank communication and response validation |
| PaymentsRepository | Thread-safe payment storage and retrieval |
| BankSettings | Strongly typed acquiring bank configuration |

Abstractions have been introduced where they provide meaningful separation or testability, rather than implementing additional architectural patterns unnecessarily.

### Payment Processing Flow

```mermaid
flowchart TD
    A[Submit payment] --> B[Validate request]
    B --> C{Valid?}

    C -->|No| D[400 - Rejected]
    C -->|Yes| E[Generate payment ID]

    E --> F[Contact acquiring bank]
    F --> G{Bank outcome}

    G -->|Timeout| H[504 - Gateway Timeout]
    G -->|Communication failure| I[502 - Bad Gateway]
    G -->|Invalid response| I

    G -->|Authorised| J[Authorised payment]
    G -->|Declined| K[Declined payment]

    J --> L[Map safe payment response]
    K --> L

    L --> M[Persist payment]
    M --> N[200 - OK]
```

Only authorised and declined payments are persisted. Rejected payments and technical bank failures are not stored as completed payments.

## Implementation Changes and Rationale

The solution was developed incrementally through feature branches and pull requests.

### Payment Service

Introduced `PaymentService` to separate payment orchestration from HTTP handling.

This keeps the controller focused on its responsibilities and allows payment processing to be tested independently of the API.

### Payment Validation

Introduced a dedicated validation helper to centralise payment validation rules and prevent invalid requests from reaching the acquiring bank.

Card numbers and CVVs were changed to strings to preserve leading zeros. Supported currencies are defined through an enumeration whilst retaining a string-based API contract.

Validation errors are accumulated rather than returning only the first failure.

### Acquiring Bank Integration

Introduced `IBankClient` and `BankClient` using a typed `HttpClient`.

The bank integration is isolated from payment processing, providing a clear boundary for testing and preventing external API contracts from leaking into the merchant-facing API.

Separate request and response models are used to support the bank's required JSON property names and expiry date format.

Cancellation tokens are propagated throughout the payment processing flow.

### Rejected Payment Handling

Introduced `PaymentValidationException` and `RejectedPaymentResponse` to provide explicit and consistent handling of invalid payments.

Validation failures return HTTP 400 without contacting the acquiring bank or persisting a payment.

### Thread-Safe Payment Persistence

Replaced the original storage collection with a `ConcurrentDictionary`.

As the repository is registered as a singleton, concurrent access must be supported safely across HTTP requests.

`TryAdd` prevents existing payment records from being accidentally overwritten.

In-memory persistence has been retained to avoid introducing database infrastructure outside the assessment requirements.

### Payment Retrieval

Updated the retrieval endpoint to return stored payment information or HTTP 404 when the payment does not exist.

Both authorised and declined payments are retrievable without requiring additional communication with the acquiring bank.

### Bank Error Handling

Introduced a common `BankException` with explicit failure classifications.

Communication failures and invalid responses return HTTP 502, whilst bank timeouts return HTTP 504.

Internal exception details are excluded from handled API error responses.

Automatic retries have deliberately not been implemented because payment requests are potentially non-idempotent. Retrying an ambiguous bank failure could result in duplicate charges.

### Bank Response Validation

Added validation beyond checking the bank's HTTP status code.

Null, malformed and incomplete bank responses are rejected. Authorised responses must contain a non-empty authorisation code.

The authorisation status is marked as a required JSON property to prevent missing values from being incorrectly interpreted as declined payments.

### Configuration

Introduced strongly typed `BankSettings` using the .NET Options pattern.

Bank client registration is encapsulated within a service collection extension to keep application startup focused on composition.

The bank URL and timeout are validated during application startup, preventing invalid configuration from remaining undetected until a payment is submitted.

Default configuration:

```json
{
  "Bank": {
    "BaseUrl": "http://localhost:8080/",
    "TimeoutSeconds": 5
  }
}
```

Settings can be overridden using standard ASP.NET Core configuration providers, including environment variables.

### Structured Logging

Introduced structured logging using the built-in .NET `ILogger` abstraction.

Logging includes payment identifiers, payment outcomes, validation error counts, bank failure classifications and bank operation timings.

Payment identifiers are included within logging scopes to support correlation between payment service and bank client events.

Console logging uses JSON formatting with UTC timestamps.

No external logging framework has been introduced.

## Testing and Continuous Integration

The solution uses xUnit, Moq and `WebApplicationFactory`, with separate unit and component test projects.

| Test Area | Coverage |
|-----------|----------|
| Validation | Valid requests, invalid requests and boundary conditions |
| Payment Service | Payment orchestration, mapping and business outcomes |
| Bank Client | HTTP communication, serialisation, response validation and failures |
| Repository | Storage, retrieval, duplicate identifiers and concurrency |
| Component Tests | Payment lifecycle, HTTP responses and sensitive data exposure |

Unit tests isolate individual components and external dependencies.

Component tests exercise the ASP.NET Core request pipeline, including routing, controllers, dependency injection, validation, payment processing and persistence.

The acquiring bank is mocked to keep automated tests deterministic and independent of external infrastructure.

The supplied Docker simulator can additionally be used for manual end-to-end verification.

### Continuous Integration

A GitHub Actions workflow restores dependencies, builds the solution and runs the automated tests on:

- Pull requests targeting `main`.
- Pushes to `main`.

This provides automated feedback throughout development and helps prevent regressions.

## Security and Sensitive Data

The implementation minimises the retention and exposure of sensitive cardholder information.

- Full card numbers and CVVs are excluded from stored payment records.
- Only the last four card digits are retained.
- Sensitive request values are excluded from explicit application logging.
- Validation errors do not include sensitive input values.
- Handled bank failures return sanitised error responses.
- Swagger is restricted to the development environment.
- HTTPS redirection is enabled.

Separate request and response models reduce the risk of accidentally exposing sensitive information through serialisation.

Component tests inspect raw API responses to verify that full card numbers and CVVs are not returned.

HTTP bank communication remains supported for compatibility with the local simulator.

This implementation is intended for a technical assessment and does not claim PCI DSS compliance.

## Assumptions and Trade-offs

The following decisions have been made to keep the implementation proportionate to the assessment.

| Decision | Rationale / Trade-off |
|----------|----------------------|
| In-memory persistence | Avoids unnecessary infrastructure, but records are lost on restart |
| No automatic retries | Avoids duplicate charges when payment outcomes are uncertain |
| Integer monetary amounts | Avoids floating-point precision issues |
| String card numbers and CVVs | Preserves leading zeros |
| Uppercase currency codes | Provides a predictable and explicit validation contract |
| No Luhn checksum validation | Validation follows the specified card number format requirements |
| UTC expiry validation | Provides consistent date handling across environments |
| Numeric payment statuses | Retains the supplied API response contract |
| Integer last four digits | Retains the supplied contract, but does not preserve leading zeros |
| No merchant authentication | Outside the scope of the assessment |

The gateway does not retain bank authorisation codes or reconcile unknown payment outcomes.

Duplicate payment identifier protection does not provide request-level idempotency.

Bank processing and local persistence are separate operations, meaning an application failure between these operations could result in an unrecorded payment.

## Production Considerations

Further development into a production payment gateway would prioritise:

- **Durable persistence:** Database-backed storage supporting multiple application instances, payment auditing and recovery.
- **Idempotency:** Protection against duplicate payment submissions and safe handling of retries.
- **Payment reconciliation:** Resolving unknown outcomes following bank timeouts or application failures.
- **Authentication and authorisation:** Merchant authentication and ownership-based access to payment records.
- **Resilience:** Circuit breakers, rate limiting and concurrency controls.
- **Observability:** Distributed tracing, metrics, dashboards and operational alerting.
- **Security:** Enforced TLS, tokenisation, secure secrets management and appropriate PCI DSS controls.
- **Testing:** Automated simulator-backed end-to-end tests, performance testing and load testing.

These concerns have deliberately not been implemented where they would introduce complexity beyond the assessment requirements.
