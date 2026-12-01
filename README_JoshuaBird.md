
# Checkout.com — Payment Gateway Challenge

## Overview

This project implements a simplified payment gateway using C# and ASP.NET Core .NET 8, based on the Checkout.com payment gateway technical assessment.

The gateway acts as an intermediary between a merchant and an acquiring bank, providing functionality to:

- Submit card payments.
- Validate incoming payment requests.
- Forward valid payments to an acquiring bank.
- Process authorised and declined payment responses.
- Reject invalid payments before contacting the bank.
- Store and retrieve processed payments.
- Handle acquiring bank failures and timeouts.
- Protect sensitive cardholder information.

The implementation focuses on maintainability, separation of responsibilities, reliability, testability and security, while remaining proportionate to the requirements of the technical assessment.

The original assessment instructions can be found at:

https://github.com/cko-recruitment/

---


## Solution Architecture

```mermaid
flowchart TB
    Merchant["Merchant<br/>External API Consumer"]

    subgraph Gateway["Payment Gateway — ASP.NET Core .NET 8"]

        Controller["PaymentsController<br/>HTTP endpoints"]

        Service["PaymentService<br/>Payment orchestration"]

        Validator["PaymentRequestValidationHelper<br/>Business validation rules"]

        subgraph Integration["Bank Integration"]
            Interface["IBankClient"]
            BankClient["BankClient<br/>Typed HttpClient<br/>Bank response validation"]
            Interface -.->|Implemented by| BankClient
        end

        subgraph Persistence["In-Memory Persistence"]
            Repository["PaymentsRepository<br/>Singleton"]
            Store[("ConcurrentDictionary<br/>Thread-safe payment storage")]
            Repository --> Store
        end

        subgraph Infrastructure["Cross-Cutting Concerns"]
            Config["BankSettings<br/>Options and startup validation"]
            Logging["ILogger<br/>Structured JSON logging"]
            Exceptions["Exception handling<br/>HTTP error mapping"]
        end

        Controller -->|Process payment| Service
        Controller -->|Retrieve payment| Repository

        Service -->|Validate request| Validator
        Service -->|Submit payment| Interface
        Service -->|Persist outcome| Repository

        Config -.-> BankClient
        Service -.-> Logging
        BankClient -.-> Logging
        Controller -.-> Exceptions
    end

    Bank["Acquiring Bank Simulator<br/>Docker / Mountebank<br/>Port 8080"]

    Merchant <-->|HTTP / JSON| Controller
    BankClient <-->|POST /payments| Bank

    classDef external fill:#fff7ed,stroke:#d97706,color:#92400e
    classDef application fill:#eff6ff,stroke:#2563eb,color:#1e3a8a
    classDef component fill:#f0fdfa,stroke:#0d9488,color:#134e4a
    classDef infrastructure fill:#f8fafc,stroke:#64748b,color:#334155

    class Merchant,Bank external
    class Controller,Service application
    class Validator,Interface,BankClient,Repository,Store component
    class Config,Logging,Exceptions infrastructure
```

## Table of Contents

- Getting Started
- API Endpoints
- Payment Statuses
- Request Validation
- Architecture
- Payment Processing Flow
- Acquiring Bank Integration
- Payment Persistence
- Error Handling
- Configuration
- Logging and Observability
- Security and Sensitive Data
- Testing
- Continuous Integration
- Implementation History
- Architectural Decisions
- Assumptions
- Limitations
- Future Improvements

---

## Getting Started

### Prerequisites

The following are required to run the application locally:

- .NET 8 SDK
- Docker and Docker Compose
- Git

Visual Studio, Rider or Visual Studio Code can optionally be used for development.

### Clone the Repository

```bash
git clone https://github.com/ShinyBugSnatcher/payment-gateway-challenge-dotnet.git
cd payment-gateway-challenge-dotnet
```

### Start the Acquiring Bank Simulator

The assessment provides a Docker-based acquiring bank simulator using Mountebank.

From the root of the repository, run:

```bash
docker compose up -d
```

The simulator will be available at:

```text
http://localhost:8080
```

The supplied simulator configuration has been retained without modification.

### Restore Dependencies

```bash
dotnet restore PaymentGateway.sln
```

### Build the Solution

```bash
dotnet build PaymentGateway.sln
```

### Run the Payment Gateway

```bash
dotnet run --project src/PaymentGateway.Api
```

Using the supplied launch profile, the API is available at:

```text
https://localhost:7092
http://localhost:5067
```

### Swagger

Swagger is available when running in the development environment:

```text
https://localhost:7092/swagger
```

If the local HTTPS development certificate is not trusted, run:

```bash
dotnet dev-certs https --trust
```

Swagger can be used to submit payments, retrieve payment details and inspect the API contracts.

Only synthetic card details should be used when interacting with this application.

### Run the Tests

```bash
dotnet test PaymentGateway.sln
```

The automated tests do not require the acquiring bank simulator to be running.

### Stop the Bank Simulator

```bash
docker compose down
```

---

## API Endpoints

| Method | Endpoint | Description |
|--------|----------|-------------|
| POST | `/api/payments` | Submit a payment for processing |
| GET | `/api/payments/{id}` | Retrieve a previously processed payment |

### Submit a Payment

```http
POST /api/payments
Content-Type: application/json
```

#### Example Request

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

The amount is represented in the smallest denomination of the currency.

For example:

- GBP 1000 represents £10.00.
- USD 1000 represents $10.00.
- EUR 1000 represents €10.00.

The card number and CVV are represented as strings because they are identifiers rather than numerical values used in calculations.

This also preserves leading zeros.

### Authorised Payment Response

```http
HTTP/1.1 200 OK
```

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

An authorised payment has been successfully accepted by the acquiring bank.

### Declined Payment Response

```http
HTTP/1.1 200 OK
```

```json
{
  "id": "7e345ea2-bacf-4f7a-8589-93a40d255d42",
  "status": 1,
  "cardNumberLastFour": 4322,
  "expiryMonth": 12,
  "expiryYear": 2030,
  "currency": "GBP",
  "amount": 1000
}
```

A declined payment is a successfully processed request that has been declined by the acquiring bank.

A decline is therefore treated as a business outcome rather than a technical failure.

Both authorised and declined payments are stored and can subsequently be retrieved.

### Rejected Payment Response

Requests that fail payment validation return HTTP 400.

```http
HTTP/1.1 400 Bad Request
```

```json
{
  "status": 2,
  "errors": [
    "Invalid card number.",
    "Amount must be greater than zero.",
    "Invalid CVV."
  ]
}
```

Validation errors are accumulated and returned together, allowing the merchant to resolve multiple issues without repeatedly submitting the same payment.

Rejected payments are not forwarded to the acquiring bank and are not stored.

Malformed JSON and requests that fail ASP.NET Core model binding may instead return the framework's standard validation error response.

### Retrieve a Payment

```http
GET /api/payments/7e345ea2-bacf-4f7a-8589-93a40d255d41
```

If the payment exists, its previously stored details are returned.

```http
HTTP/1.1 200 OK
```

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

If the payment does not exist:

```http
HTTP/1.1 404 Not Found
```

Payment retrieval does not contact the acquiring bank.

---

## Payment Statuses

Payment outcomes are represented by the existing `PaymentStatus` enumeration.

| Status | Value | Description |
|--------|-------|-------------|
| Authorized | 0 | Payment accepted by the acquiring bank |
| Declined | 1 | Payment declined by the acquiring bank |
| Rejected | 2 | Payment rejected by gateway validation |

The original enumeration-based response contract has been retained.

A bank communication failure is not represented as a declined or rejected payment because the actual payment outcome may be unknown.

Instead, an appropriate HTTP error response is returned.

---

## Request Validation

Payment validation is implemented within `PaymentRequestValidationHelper`.

Validation is performed before any communication with the acquiring bank.

### Validation Rules

| Field | Validation |
|-------|------------|
| Card Number | Required, between 14 and 19 ASCII digits |
| Expiry Month | Between 1 and 12 |
| Expiry Year | Must not represent an expired card |
| Currency | Must be GBP, USD or EUR |
| Amount | Must be a positive integer |
| CVV | Required, either 3 or 4 ASCII digits |

### Card Number

The card number must contain between 14 and 19 digits.

Whitespace, letters and other non-numeric characters are rejected.

The card number is represented as a string to preserve its original value.

ASCII digit validation is used to avoid accepting numeric characters that may not be supported by the acquiring bank.

### Expiry Date

The expiry month must be between 1 and 12.

The expiry date is compared against the current UTC year and month.

A card remains valid throughout its expiry month.

### Currency

The following currencies are supported:

- GBP
- USD
- EUR

Supported currencies are defined within the `SupportedCurrency` enumeration.

The incoming API request retains a string-based currency property.

This allows unsupported currencies to be rejected explicitly through the gateway's validation logic while retaining a clear, conventional JSON contract.

Currency validation is case-sensitive and expects uppercase currency codes.

### Amount

Amounts must be greater than zero.

Integer minor units are used instead of floating-point values to avoid rounding and precision issues when representing monetary amounts.

### CVV

The CVV must contain either three or four ASCII digits.

It is represented as a string to preserve leading zeros.

### Validation Design

Validation has been separated from the controller and payment processing logic to:

- Improve readability.
- Avoid duplicating validation rules.
- Allow independent unit testing.
- Prevent invalid requests from reaching the acquiring bank.
- Return consistent validation errors.
- Support future changes to payment requirements.

Validation errors use static messages and do not include sensitive request values.

---

## Architecture

The application uses a straightforward layered architecture with clearly separated responsibilities.

```text
Merchant
    |
    v
PaymentsController
    |
    v
PaymentService
    |
    +--> PaymentRequestValidationHelper
    |
    +--> IBankClient
    |        |
    |        v
    |    BankClient
    |        |
    |        v
    |    Acquiring Bank Simulator
    |
    +--> PaymentsRepository
             |
             v
         ConcurrentDictionary
```

The architecture intentionally avoids unnecessary abstractions and infrastructure that would not provide meaningful benefits within the scope of the assessment.

### Project Structure

```text
payment-gateway-challenge-dotnet/
|
|-- .github/
|   |-- workflows/
|       |-- ci.yml
|
|-- src/
|   |-- PaymentGateway.Api/
|       |-- Clients/
|       |   |-- Interfaces/
|       |   |-- BankClient.cs
|       |
|       |-- Configuration/
|       |-- Controllers/
|       |-- Exceptions/
|       |-- Extensions/
|       |-- Helpers/
|       |
|       |-- Models/
|       |   |-- Enums/
|       |   |-- Requests/
|       |   |-- Responses/
|       |
|       |-- Services/
|       |   |-- PaymentService.cs
|       |   |-- PaymentsRepository.cs
|       |
|       |-- Program.cs
|       |-- appsettings.json
|
|-- test/
|   |-- PaymentGateway.Api.Tests/
|       |-- Clients/
|       |-- Services/
|       |-- Validation/
|       |-- PaymentGateway.Api.UnitTests.csproj
|
|-- PaymentGateway.Api.ComponentTests/
|   |-- PaymentLifeCycleTests.cs
|   |-- PaymentsControllerTests.cs
|
|-- imposters/
|-- docker-compose.yml
|-- PaymentGateway.sln
|-- README.md
```

### PaymentsController

The controller is responsible for the HTTP boundary of the application.

Its responsibilities include:

- Accepting incoming HTTP requests.
- Delegating payment processing to `PaymentService`.
- Retrieving existing payments from the repository.
- Mapping application exceptions to HTTP responses.
- Declaring expected HTTP response types for API documentation.

Business logic and acquiring bank communication are kept outside the controller.

### PaymentService

`PaymentService` orchestrates the payment processing workflow.

Its responsibilities include:

- Validating incoming payments.
- Generating payment identifiers.
- Mapping merchant requests to acquiring bank requests.
- Calling the acquiring bank.
- Mapping bank responses to payment responses.
- Persisting successfully processed payments.
- Recording relevant payment lifecycle events.

Keeping orchestration within a dedicated service improves separation of concerns and allows the payment workflow to be tested independently of ASP.NET Core.

### PaymentRequestValidationHelper

The validation helper contains the payment-specific validation rules.

It returns a collection of validation errors rather than terminating after the first failure.

This keeps validation logic isolated and allows comprehensive boundary and edge-case testing.

### IBankClient and BankClient

`IBankClient` defines the contract for communication with the acquiring bank.

`BankClient` implements that contract using `HttpClient`.

Separating the bank integration from payment orchestration prevents external HTTP communication and serialisation concerns from leaking into the business logic.

The interface also allows the acquiring bank to be mocked during unit and component testing.

### PaymentsRepository

The repository encapsulates in-memory payment storage.

It provides functionality to:

- Add processed payments.
- Retrieve payments by identifier.
- Prevent duplicate payment identifiers.
- Support concurrent access.

Storage implementation details remain isolated from the controller and payment processing service.

### Dependency Injection

ASP.NET Core dependency injection is used to configure application services.

| Dependency | Lifetime |
|------------|----------|
| PaymentService | Scoped |
| PaymentsRepository | Singleton |
| PaymentRequestValidationHelper | Scoped registration |
| IBankClient / BankClient | Typed HttpClient |

The repository is registered as a singleton so that payment records remain accessible across separate HTTP requests during the lifetime of the application.

The payment service is scoped to the current request.

The validation helper is stateless and is currently instantiated internally by `PaymentService`.

Bank communication is configured using `AddHttpClient`, allowing the framework to manage HTTP message handler lifetimes and connection pooling.

---

## Payment Processing Flow

The following sequence describes the lifecycle of a payment.

```mermaid
sequenceDiagram
    participant M as Merchant
    participant C as PaymentsController
    participant S as PaymentService
    participant V as ValidationHelper
    participant B as BankClient
    participant A as Acquiring Bank
    participant R as PaymentsRepository

    M->>C: POST /api/payments
    C->>S: ProcessPaymentAsync
    S->>V: Validate request

    alt Invalid payment
        V-->>S: Validation errors
        S-->>C: PaymentValidationException
        C-->>M: 400 Rejected
    else Valid payment
        V-->>S: No errors
        S->>S: Generate payment identifier
        S->>B: Process bank payment
        B->>A: POST /payments

        alt Valid bank response
            A-->>B: Authorized or declined
            B-->>S: BankPaymentResponse
            S->>S: Map payment response
            S->>R: Store payment
            S-->>C: PostPaymentResponse
            C-->>M: 200 OK
        else Bank failure
            A-->>B: Error or invalid response
            B-->>S: BankException
            S-->>C: BankException
            C-->>M: 502 or 504
        end
    end
```

### Processing Principles

- Validation occurs before contacting the bank.
- A unique gateway payment identifier is generated.
- Valid payments are submitted to the bank once.
- Only valid bank responses result in payment records being stored.
- Authorised and declined payments are both persisted.
- Rejected payments are not persisted.
- Technical bank failures do not create misleading payment outcomes.
- Retrieving a payment does not repeat the bank request.

---

## Acquiring Bank Integration

The acquiring bank integration uses a dedicated typed `HttpClient`.

The bank simulator exposes the following endpoint:

```http
POST http://localhost:8080/payments
```

### Bank Request Contract

The merchant-facing API and bank-facing API use separate request models.

The gateway maps the merchant request into the format expected by the acquiring bank.

```json
{
  "card_number": "1234567890124321",
  "expiry_date": "12/2030",
  "currency": "GBP",
  "amount": 1000,
  "cvv": "123"
}
```

Explicit JSON property mappings are defined using `JsonPropertyName`.

This ensures the bank's snake_case JSON contract remains independent of the merchant-facing API's camelCase contract.

The expiry month and year are combined into the required `MM/YYYY` format.

### Bank Response Contract

An authorised bank response:

```json
{
  "authorized": true,
  "authorization_code": "7e345ea2-bacf-4f7a-8589-93a40d255d41"
}
```

A declined bank response:

```json
{
  "authorized": false,
  "authorization_code": ""
}
```

The gateway maps the bank's boolean authorisation outcome to the appropriate `PaymentStatus`.

The bank's authorisation code is validated when required but is not included in the merchant-facing payment response.

### Bank Response Validation

A successful HTTP response does not necessarily indicate a valid application response.

The gateway therefore performs additional validation on the bank response.

The following are treated as invalid bank responses:

- Null responses.
- Malformed JSON.
- Missing authorisation status.
- Null or incorrectly typed authorisation status.
- Authorised responses without an authorisation code.
- Authorised responses with an empty or whitespace-only authorisation code.

The `authorized` property is marked with `JsonRequired`.

This is particularly important because a missing boolean property could otherwise default to `false`, incorrectly interpreting an invalid bank response as a declined payment.

Declined payments do not require an authorisation code.

Additional unexpected JSON properties are tolerated to maintain compatibility with non-breaking changes to the bank response contract.

Invalid responses are translated into a `BankException` with a failure reason of `InvalidResponse`.

### Simulator Behaviour

The provided bank simulator determines payment outcomes using the final digit of the card number.

| Final Digit | Simulator Behaviour |
|-------------|--------------------|
| 1, 3, 5, 7, 9 | Authorised |
| 2, 4, 6, 8 | Declined |
| 0 | HTTP 503 Service Unavailable |

Requests missing mandatory bank properties return HTTP 400.

This behaviour allows predictable local testing of payment outcomes.

### Manual Verification Scenarios

The following synthetic card numbers can be used to exercise the payment gateway against the simulator.

| Card Number | Expected Gateway Result |
|-------------|-------------------------|
| 1234567890124321 | HTTP 200 — Authorised |
| 1234567890124322 | HTTP 200 — Declined |
| 1234567890124320 | HTTP 502 — Bank unavailable |
| 123 | HTTP 400 — Rejected |

For valid payment scenarios, the remaining request fields must also satisfy the payment validation rules.

### Cancellation Support

Cancellation tokens are propagated from the controller through the payment service to the acquiring bank HTTP request.

This allows unnecessary work to be cancelled when the originating HTTP request is cancelled.

Caller-requested cancellation is distinguished from a bank timeout and is not incorrectly translated into a timeout error.

Cancellation does not guarantee that the acquiring bank has cancelled or reversed a payment that it has already received.

---

## Payment Persistence

Payment persistence is implemented using an in-memory repository backed by:

```csharp
ConcurrentDictionary<Guid, PostPaymentResponse>
```

### Thread Safety

The original storage implementation was replaced with a concurrent collection to support simultaneous requests safely.

ASP.NET Core can process multiple payment requests concurrently.

Using a non-thread-safe collection within a singleton repository could result in race conditions or inconsistent behaviour.

`ConcurrentDictionary` provides thread-safe collection operations without requiring manual locking around individual reads and writes.

### Duplicate Payment Identifiers

Payments are added using `TryAdd`.

If a payment with the same identifier already exists, the repository rejects the operation rather than silently overwriting the existing payment.

This protects existing payment records from accidental replacement.

### Stored Payment Information

The following information is retained:

- Payment identifier.
- Payment status.
- Last four digits of the card number.
- Expiry month.
- Expiry year.
- Currency.
- Amount.

The full card number and CVV are not stored in the payment repository.

### Persistence Decisions

Authorised and declined payments are stored because both represent valid, processed payment outcomes.

Rejected payments are not stored because they have failed gateway validation and have not been submitted to the bank.

Bank communication failures and invalid bank responses are not stored as completed payments because a reliable payment outcome has not been established.

### Why In-Memory Storage?

The original assessment does not require a database.

In-memory storage was retained to:

- Minimise infrastructure requirements.
- Simplify local execution.
- Avoid unnecessary dependencies.
- Keep the implementation focused on payment processing.
- Allow fast, isolated automated tests.

Payment records are therefore lost when the application restarts.

This implementation is not intended to provide durable or distributed payment storage.

---

## Error Handling

The gateway distinguishes between business outcomes and technical failures.

A declined payment is a valid business outcome.

A rejected payment is a validation outcome.

An acquiring bank failure is a technical failure and may leave the actual payment outcome unknown.

### HTTP Response Codes

| HTTP Status | Scenario |
|-------------|----------|
| 200 OK | Payment authorised, declined or successfully retrieved |
| 400 Bad Request | Invalid payment request |
| 404 Not Found | Payment does not exist or identifier does not match the route |
| 502 Bad Gateway | Bank communication failure or invalid bank response |
| 504 Gateway Timeout | Acquiring bank request timed out |
| 500 Internal Server Error | Unexpected application failure |

### PaymentValidationException

`PaymentValidationException` represents an invalid payment request.

It contains the validation errors generated by the payment validation helper.

The controller translates this exception into a rejected payment response with HTTP 400.

### BankException

Bank failures are represented using a common `BankException` and a `BankFailureReason` enumeration.

The supported failure reasons are:

- CommunicationFailure
- Timeout
- InvalidResponse

Using a common exception type avoids creating a separate exception hierarchy for every bank failure while maintaining explicit failure classification.

The controller maps the failure reason to the relevant HTTP response.

### Bank Communication Failures

Communication failures include:

- Connection failures.
- An unavailable acquiring bank.
- Non-successful HTTP responses from the bank.

These failures are returned as HTTP 502 Bad Gateway.

### Bank Timeouts

Bank requests are subject to a configurable timeout.

When the acquiring bank does not respond within the configured timeout, the gateway returns HTTP 504 Gateway Timeout.

Caller cancellation is allowed to propagate separately.

### Problem Details

Technical bank failures are returned using ASP.NET Core `ProblemDetails`.

For example:

```json
{
  "title": "Acquiring bank communication failed.",
  "status": 502
}
```

The actual response may also contain standard framework-generated metadata.

Internal exception messages, stack traces and bank response payloads are not intentionally included in these handled error responses.

### Retry Strategy

Automatic retries have deliberately not been implemented.

Payment operations are potentially non-idempotent.

A timeout or connection failure does not necessarily mean that the acquiring bank failed to process the payment.

Automatically retrying the request could therefore result in duplicate charges.

A production retry strategy would require additional guarantees, such as:

- Idempotency keys.
- Acquiring bank idempotency support.
- Durable payment tracking.
- Payment reconciliation.
- Explicit handling of unknown payment outcomes.

Until those guarantees exist, a payment request is not automatically retried by the gateway.

---

## Configuration

Acquiring bank configuration is managed using the .NET Options pattern.

Configuration is represented by the `BankSettings` class.

### Default Configuration

```json
{
  "Bank": {
    "BaseUrl": "http://localhost:8080/",
    "TimeoutSeconds": 5
  }
}
```

### Configuration Properties

| Property | Description | Default |
|----------|-------------|---------|
| BaseUrl | Base address of the acquiring bank | http://localhost:8080/ |
| TimeoutSeconds | Maximum bank HTTP request duration | 5 seconds |

These values can be overridden through standard ASP.NET Core configuration providers.

For example, using environment variables:

```text
Bank__BaseUrl=https://example-bank.com/
Bank__TimeoutSeconds=10
```

### Configuration Validation

Bank settings are validated during application startup.

The following requirements are enforced:

- The base URL must be an absolute HTTP or HTTPS URL.
- The configured timeout must be greater than zero.

`ValidateOnStart` is used to detect invalid configuration before the application begins processing payments.

This prevents configuration errors from remaining undetected until the first payment request.

### Service Registration

Bank client registration is encapsulated within the `AddBankClient` extension method.

This keeps `Program.cs` focused on application composition and avoids embedding acquiring bank configuration logic within the application startup file.

### Why the Options Pattern?

The Options pattern provides:

- Strongly typed configuration.
- Centralised configuration binding.
- Startup validation.
- Environment-specific configuration.
- Improved separation of concerns.

The local bank simulator address is a default configuration value rather than a hardcoded dependency within `BankClient`.

---

## Logging and Observability

Structured logging has been added using the built-in .NET `ILogger<T>` abstraction.

The implementation avoids introducing external logging frameworks where the standard .NET logging infrastructure is sufficient.

### Payment Lifecycle Logging

The payment service records events relating to:

- The start of payment processing.
- The number of validation errors.
- The generated payment identifier.
- The final payment status.

A logging scope containing the payment identifier is created after successful validation.

This allows subsequent payment and acquiring bank logs to be correlated where logging scopes are included.

### Acquiring Bank Logging

The bank client records:

- Bank request initiation.
- Bank communication failures.
- Bank timeout events.
- Invalid bank responses.
- Relevant HTTP failure status codes.
- Bank operation duration.

Operation duration is measured using `Stopwatch`, providing an elapsed-time measurement independent of wall-clock changes.

### Logging Levels

| Level | Usage |
|-------|-------|
| Debug | Detailed payment and bank processing events |
| Information | Payment outcomes and validation rejection counts |
| Warning | Bank timeouts |
| Error | Bank communication failures and invalid responses |

### Structured Logging Format

Console logging is configured to use JSON formatting.

The configuration includes:

- UTC timestamps.
- Structured log properties.
- Logging scopes.
- Configurable logging levels.

Structured logging allows events to be queried and filtered more effectively when forwarded to a logging or observability platform.

### Sensitive Data

The application's explicit logging statements do not record:

- Full card numbers.
- CVVs.
- Raw payment request bodies.
- Raw bank request bodies.
- Raw bank response bodies.

Operational logging focuses on identifiers, outcomes, failure classifications and timings rather than cardholder information.

---

## Security and Sensitive Data

Payment processing involves sensitive financial information.

The implementation therefore aims to minimise the retention and exposure of cardholder data.

### Card Number Handling

The full card number is used for request validation and communication with the acquiring bank.

Only the last four digits are included in the processed payment response and stored payment record.

The full card number is not stored in the payment repository.

### CVV Handling

The CVV is used for validation and communication with the acquiring bank.

It is excluded from:

- Stored payment records.
- Merchant-facing payment responses.
- Explicit application logging.

### Validation Errors

Payment validation messages describe the reason for validation failure without including the original sensitive input.

### Error Response Sanitisation

Handled acquiring bank failures are translated into generic API error responses.

Internal exception messages and raw acquiring bank payloads are not returned to the merchant.

### Separate Request and Response Models

Separate models are used for:

- Incoming merchant payment requests.
- Acquiring bank requests.
- Acquiring bank responses.
- Processed payment responses.
- Rejected payment responses.

This prevents the original request object from being reused directly as a response or stored payment record.

It also reduces the risk of accidentally exposing sensitive fields through automatic serialisation.

### Transport Security

HTTPS redirection is enabled for the payment gateway.

HTTP communication remains supported for compatibility with the supplied local acquiring bank simulator.

A production environment would require enforced TLS for all external payment communication.

### Swagger

Swagger is enabled only within the development environment.

### Secrets

The reviewed application configuration does not contain hardcoded credentials or API secrets.

Production credentials would require an appropriate secure secrets management solution.

### Security Testing

Component tests inspect the raw JSON returned by both payment submission and payment retrieval endpoints.

This verifies that:

- The full card number is not returned.
- The original card number property is not exposed.
- The CVV property is not exposed.
- The expected last four card digits are returned.

Inspecting raw JSON is important because deserialisation into a known response model could otherwise silently ignore unexpected sensitive properties.

Bank failure tests also verify that internal exception messages are not returned to the merchant.

### PCI DSS

This implementation is intended for a technical assessment and does not claim PCI DSS compliance.

The security controls implemented here are intentionally limited to the scope of the assessment.

A production payment gateway would require considerably more extensive security, infrastructure, operational and compliance controls.

---

## Testing

Automated testing is separated into unit tests and component tests.

The objective is to provide confidence in both individual application components and their interaction through the API.

### Testing Technologies

- xUnit
- Moq
- Microsoft.AspNetCore.Mvc.Testing
- WebApplicationFactory

### Unit Tests

Unit tests cover individual application components and business rules.

The unit test project is located at:

```text
test/PaymentGateway.Api.Tests/
```

#### PaymentRequestValidatorTests

Covers payment validation rules, including:

- Valid payment requests.
- Minimum and maximum card number lengths.
- Invalid card number lengths.
- Non-numeric card numbers.
- Null, empty and whitespace values.
- Invalid expiry months.
- Expired cards.
- Current expiry month.
- Future expiry dates.
- Supported and unsupported currencies.
- Case-sensitive currency validation.
- Invalid numeric currency values.
- Minimum and maximum integer amounts.
- Zero and negative amounts.
- Valid three-digit and four-digit CVVs.
- CVVs containing leading zeros.
- Invalid CVV values.
- Multiple simultaneous validation failures.

Parameterized tests are used where appropriate to cover multiple input variations without duplicating test logic.

#### PaymentServiceTests

Covers the payment processing workflow, including:

- Authorised payment processing.
- Declined payment processing.
- Prevention of bank calls for invalid requests.
- Returning multiple validation errors.
- Contacting the bank once for a valid payment.
- Mapping merchant requests to bank requests.
- Mapping bank outcomes to payment responses.
- Generation of payment identifiers.

The acquiring bank is mocked using `IBankClient`.

This allows payment orchestration to be tested without depending on external HTTP communication.

#### BankClientTests

Covers acquiring bank integration behaviour, including:

- Authorised bank responses.
- Declined bank responses.
- Correct HTTP method and endpoint.
- Correct bank request JSON property names.
- Non-successful HTTP responses.
- Bank communication failures.
- Unreachable bank scenarios.
- Bank request timeouts.
- Caller cancellation.
- Null bank responses.
- Malformed JSON.
- Missing authorisation status.
- Incorrectly typed authorisation status.
- Missing authorisation codes.
- Empty or whitespace authorisation codes.
- Compatibility with additional bank response properties.

HTTP communication is isolated using a mocked `HttpMessageHandler`.

This allows the actual bank client behaviour, serialisation and error handling to be exercised without running the acquiring bank simulator.

#### PaymentRepositoryTests

Covers payment persistence, including:

- Storing a payment.
- Retrieving an existing payment.
- Retrieving a non-existent payment.
- Preventing duplicate payment identifiers.
- Concurrent payment storage.

Concurrency testing is particularly important because the repository is registered as a singleton and is shared across HTTP requests.

### Component Tests

Component tests are located within:

```text
PaymentGateway.Api.ComponentTests/
```

These tests use `WebApplicationFactory` to host the ASP.NET Core application within a test environment.

Unlike isolated unit tests, component tests exercise the interaction between:

- HTTP routing.
- Request serialisation and deserialisation.
- Dependency injection.
- Controllers.
- Payment validation.
- Payment processing services.
- Payment persistence.
- Exception handling.
- Response serialisation.

The external acquiring bank is replaced with a mocked `IBankClient` where required.

This keeps component tests deterministic while still exercising the application's internal processing pipeline.

#### PaymentsControllerTests

Covers payment retrieval behaviour, including:

- Retrieving authorised payments.
- Retrieving declined payments.
- Returning HTTP 404 for unknown payment identifiers.
- Returning HTTP 404 for identifiers that do not match the expected GUID format.

#### PaymentLifecycleTests

Covers the payment lifecycle through the API, including:

- Submitting and retrieving authorised payments.
- Submitting and retrieving declined payments.
- Preservation of stored payment details.
- Rejecting invalid payment requests.
- Preventing acquiring bank calls for invalid payments.
- Returning HTTP 404 for unknown payments.
- Returning HTTP 502 for bank communication failures.
- Returning HTTP 502 for invalid bank responses.
- Returning HTTP 504 for bank timeouts.
- Preventing internal bank exception details from being exposed.
- Preventing sensitive card data from being returned.

### Testing Strategy

The testing approach follows several principles:

- Test business behaviour rather than implementation details.
- Cover successful and unsuccessful payment outcomes.
- Include validation boundaries and edge cases.
- Isolate external dependencies.
- Keep tests deterministic.
- Verify the HTTP contract through component tests.
- Avoid unnecessary duplication.
- Prevent regressions in sensitive data handling.

### Running Tests

Run all tests:

```bash
dotnet test PaymentGateway.sln
```

Run unit tests:

```bash
dotnet test test/PaymentGateway.Api.Tests/PaymentGateway.Api.UnitTests.csproj
```

Run component tests:

```bash
dotnet test PaymentGateway.Api.ComponentTests
```

### End-to-End Testing

The supplied Docker-based bank simulator can be used for manual end-to-end verification.

This provides an additional level of confidence by exercising the actual HTTP communication between the gateway and the acquiring bank.

The automated unit and component tests intentionally do not depend on the simulator.

An automated simulator-backed end-to-end test suite has not been introduced.

---

## Continuous Integration

A GitHub Actions CI workflow has been introduced.

The workflow is located at:

```text
.github/workflows/ci.yml
```

The workflow runs when:

- A pull request targets `main`.
- Changes are pushed to `main`.

The pipeline performs the following steps:

1. Checks out the repository.
2. Installs the .NET 8 SDK.
3. Restores project dependencies.
4. Builds the solution in Release configuration.
5. Runs the automated test suite.

This provides immediate feedback when changes introduce compilation errors or test regressions.

The `Build and Test` job can be configured as a required status check through GitHub branch protection to prevent failing changes from being merged.

### Development Workflow

Development has been organised into individual feature branches and pull requests.

This approach provides:

- Clear separation of changes.
- Traceable implementation history.
- Smaller, more focused reviews.
- Automated testing before integration.
- Reduced risk of introducing unrelated changes.

---

## Implementation History

The solution was developed incrementally from the original Checkout.com assessment template.

Each feature focused on a specific responsibility or improvement.

| Feature | Changes | Rationale |
|---------|---------|-----------|
| FEAT-01 | Introduced PaymentService | Separate payment orchestration from the controller |
| FEAT-02 | Added payment validation, validation tests and CI | Prevent invalid payments and establish automated quality checks |
| FEAT-03 | Added acquiring bank integration and BankClient tests | Isolate external communication and verify the bank contract |
| FEAT-04 | Added rejected payment handling | Provide consistent validation errors and HTTP 400 responses |
| FEAT-05 | Added thread-safe payment persistence | Support concurrent access and prevent accidental record replacement |
| FEAT-06 | Updated payment retrieval and reorganised unit tests | Complete the payment lifecycle and improve project organisation |
| FEAT-07 | Added bank failure and timeout handling | Distinguish technical failures from payment declines |
| FEAT-08 | Added component test coverage and consolidated bank exceptions | Verify application behaviour through the API |
| FEAT-09 | Added bank response validation | Prevent malformed bank responses from being interpreted as valid payments |
| FEAT-10 | Added structured logging | Improve operational visibility and payment correlation |
| Configuration hardening | Added strongly typed bank settings and startup validation | Detect invalid configuration early |
| Security review | Added sensitive data regression tests | Prevent accidental exposure of cardholder information |

### Pull Request History

| Pull Request | Description |
|--------------|-------------|
| #1 | Added PaymentService |
| #2 | Added payment request validation and CI |
| #3 | Added acquiring bank integration |
| #4 | Added BankClient test coverage |
| #5 | Updated rejected payment and validation error handling |
| #6 | Added thread-safe payment persistence |
| #7 | Updated payment retrieval and not-found handling |
| #8 | Reorganised the unit test project |
| #9 | Added acquiring bank failure and timeout handling |
| #10 | Added component test coverage and improved bank exception handling |
| #11 | Added bank response validation |
| #12 | Added structured logging and configuration improvements |
| #13 | Added sensitive data exposure regression tests |

The implementation history is available through the repository's Git commit history and pull requests.

---

## Architectural Decisions

The following decisions were made to balance maintainability, reliability and the scope of the assessment.

### 1. Separate Payment Orchestration from HTTP Handling

**Decision**

Introduce a dedicated `PaymentService` rather than implementing the entire payment workflow within the controller.

**Rationale**

Controllers should primarily manage the HTTP boundary.

Separating payment processing improves readability, testability and maintainability.

It also prevents business logic from becoming tightly coupled to ASP.NET Core.

### 2. Separate Acquiring Bank Integration

**Decision**

Introduce `IBankClient` and `BankClient`.

**Rationale**

Acquiring bank communication is an external dependency with its own request contract, failure modes and configuration.

Encapsulating this dependency allows its implementation to evolve without requiring changes to payment orchestration.

It also provides a clear mocking boundary for automated tests.

### 3. Use a Typed HttpClient

**Decision**

Use ASP.NET Core `AddHttpClient` registration.

**Rationale**

The framework provides HTTP message handler lifetime management, connection pooling and dependency injection integration.

This avoids manually constructing an `HttpClient` for each individual payment.

### 4. Retain Separate Merchant and Bank Models

**Decision**

Use separate data models for merchant requests, bank requests and responses.

**Rationale**

The merchant and acquiring bank represent separate contracts.

Changes to bank property names or formats should not directly affect the public payment gateway contract.

Separate response models also reduce the risk of unintentionally exposing sensitive request fields.

### 5. Represent Monetary Amounts Using Integer Minor Units

**Decision**

Retain integer-based monetary amounts.

**Rationale**

Floating-point values can introduce precision and rounding errors.

Minor units provide an exact representation for the supported currencies without requiring additional currency conversion logic.

### 6. Represent Card Numbers and CVVs as Strings

**Decision**

Use strings for card numbers and CVVs.

**Rationale**

These values represent identifiers rather than quantities.

Strings preserve leading zeros and avoid inappropriate numerical operations.

### 7. Restrict Supported Currencies Through an Enumeration

**Decision**

Define supported currencies using `SupportedCurrency` while retaining a string-based API request.

**Rationale**

This centralises the supported currencies while allowing invalid currency values to be handled explicitly by payment validation.

It also prevents the public API from unintentionally accepting numeric enumeration values.

### 8. Return All Payment Validation Errors

**Decision**

Accumulate validation errors rather than rejecting the request after the first failure.

**Rationale**

This improves the merchant experience and reduces repeated invalid submissions.

It also provides a single consistent validation mechanism.

### 9. Use Thread-Safe In-Memory Persistence

**Decision**

Replace the original collection with `ConcurrentDictionary`.

**Rationale**

The singleton repository is shared across concurrent HTTP requests.

A concurrent collection provides safe reads and writes without introducing unnecessary manual synchronisation.

A database would provide durability but would add infrastructure outside the assessment requirements.

### 10. Persist Authorised and Declined Payments

**Decision**

Store both successful authorisations and valid declines.

**Rationale**

A declined payment is still a legitimate payment processing outcome.

Merchants should be able to retrieve the details of either outcome.

Rejected payments and technical bank failures are not represented as completed payments.

### 11. Return HTTP 200 for Declined Payments

**Decision**

Return HTTP 200 for both authorised and declined payment outcomes.

**Rationale**

A declined payment does not indicate that the HTTP request failed.

The gateway has successfully processed the request and obtained a valid response from the acquiring bank.

The payment status communicates the business outcome.

### 12. Separate Technical Failures from Business Outcomes

**Decision**

Use explicit bank failure classifications and map them to HTTP 502 or HTTP 504.

**Rationale**

A communication failure does not establish whether the bank authorised or declined a payment.

Returning a declined status would therefore be misleading.

Technical failures must remain distinguishable from valid payment outcomes.

### 13. Validate Acquiring Bank Responses

**Decision**

Validate response contents in addition to checking HTTP status codes.

**Rationale**

A successful HTTP response can still contain invalid or incomplete information.

In particular, a missing boolean authorisation property must not silently become a declined payment.

The gateway should only persist a payment when a valid bank response has been obtained.

### 14. Avoid Automatic Payment Retries

**Decision**

Do not automatically retry acquiring bank payment requests.

**Rationale**

Payment operations can have financial side effects.

Retrying an ambiguous failure without idempotency guarantees could result in duplicate charges.

Correctness takes priority over automatically recovering from transient failures.

### 15. Use Strongly Typed Configuration

**Decision**

Introduce `BankSettings`, the Options pattern and startup validation.

**Rationale**

Configuration should remain external to the application logic.

Invalid configuration should be detected during startup rather than during payment processing.

### 16. Use Built-In Structured Logging

**Decision**

Use `ILogger<T>` with structured message templates and JSON console output.

**Rationale**

The built-in logging infrastructure provides the required operational visibility without introducing additional dependencies.

Structured events also support future integration with centralised logging platforms.

### 17. Minimise Sensitive Data Retention

**Decision**

Persist and return only the last four digits of the card number.

**Rationale**

The full card number and CVV are unnecessary for retrieving payment details.

Reducing the amount of sensitive information retained reduces the potential impact of accidental exposure.

### 18. Separate Unit and Component Tests

**Decision**

Maintain distinct unit and component test projects.

**Rationale**

Unit tests provide fast feedback on individual components.

Component tests provide confidence in the interaction between application components and the public HTTP contract.

The two approaches provide complementary coverage.

### 19. Retain a Proportionate Architecture

**Decision**

Avoid introducing additional architectural frameworks or distributed infrastructure.

**Rationale**

Patterns such as CQRS, MediatR, event sourcing, microservices and generic repository abstractions would add complexity without providing a clear benefit for the current requirements.

The implementation uses explicit responsibilities and introduces abstractions where they provide meaningful separation or testability.

---

## Assumptions

The following assumptions were made during implementation:

- The acquiring bank simulator represents the external acquiring bank.
- The gateway supports GBP, USD and EUR.
- Currency codes are provided in uppercase.
- Payment amounts are supplied in integer minor units.
- A valid payment amount must be greater than zero.
- Card expiry is evaluated using the current UTC month and year.
- Cards remain valid throughout their expiry month.
- Card number validation is limited to the format required by the assessment.
- Luhn checksum validation is not required.
- A bank authorisation code is required for authorised payments.
- A declined payment does not require an authorisation code.
- Authorised and declined payments should be retrievable.
- Rejected payments should not be stored.
- Technical bank failures should not be stored as completed payments.
- In-memory persistence is sufficient for the assessment.
- The gateway operates as a single application instance.
- Authentication and merchant authorisation are outside the assessment scope.
- HTTP communication is acceptable for the supplied local simulator.
- Payment identifiers are generated by the gateway using GUIDs.
- The original integer representation of the last four card digits is retained.
- Numeric enumeration serialisation is retained for payment statuses.

---

## Limitations

The application is designed as a technical assessment rather than a production-ready payment platform.

### In-Memory Persistence

Payment records are lost when the application restarts.

Records are not shared between multiple application instances.

The in-memory repository also has no eviction or retention mechanism.

### Idempotency

The gateway does not currently support merchant-provided idempotency keys.

Repeated submissions of the same payment request are treated as separate payment operations.

Duplicate payment identifier protection does not provide payment request idempotency.

### Unknown Payment Outcomes

A bank timeout or communication failure may occur after the bank has already processed a payment.

The gateway cannot currently reconcile these ambiguous outcomes.

### Payment Storage Consistency

Bank processing and repository persistence are separate operations.

If the application fails after the bank has accepted a payment but before the payment record is stored, the gateway cannot currently recover that record automatically.

### Authentication and Authorisation

The API does not authenticate merchants.

Payment retrieval is not restricted by merchant ownership.

Payment identifiers must not be treated as an authentication or authorisation mechanism.

### Sensitive Data Handling

Although sensitive values are excluded from stored payment records and explicit logging, the gateway still receives and transmits full card numbers and CVVs.

The application does not provide comprehensive memory protection, tokenisation or infrastructure-level data loss prevention.

### Last Four Card Digits

The original API response contract represents the last four card digits as an integer.

As a result, leading zeros are not preserved in the returned value.

For example, a card ending in `0123` is represented as `123`.

This behaviour has been retained to avoid changing the supplied response contract.

A production contract would preferably represent the last four digits as a string.

### Bank Authorization Code

The bank authorisation code is validated for authorised responses but is not retained in the stored payment record.

A production gateway would likely require this information for reconciliation and transaction auditing.

### Resilience

Automatic retries, circuit breakers, bulkheads and rate limiting have not been implemented.

These would require careful consideration of payment-specific side effects and failure semantics.

### End-to-End Test Automation

Automated tests isolate external acquiring bank communication.

The supplied bank simulator can be used for manual end-to-end verification, but an automated simulator-backed test suite is not included.

---

## Future Improvements

The following improvements would be considered when developing the application into a production payment gateway.

### Durable Payment Persistence

Introduce a database to:

- Retain payment records across application restarts.
- Support multiple application instances.
- Enable payment auditing.
- Support transaction reconciliation.
- Apply appropriate data retention policies.

### Idempotent Payment Processing

Introduce merchant-provided idempotency keys and durable request tracking.

This would prevent repeated submissions from accidentally creating duplicate payments.

Where supported, idempotency guarantees should extend to the acquiring bank.

### Payment Reconciliation

Introduce reconciliation mechanisms to resolve unknown payment outcomes.

This would be particularly important following:

- Bank timeouts.
- Network failures.
- Application crashes.
- Persistence failures.

A more comprehensive payment lifecycle may include pending or unknown payment statuses.

### Merchant Authentication and Authorisation

Introduce appropriate merchant authentication.

Authorisation would ensure merchants can only submit and retrieve payments associated with their own accounts.

### Improved Resilience

Introduce carefully designed resilience policies, potentially including:

- Circuit breakers.
- Concurrency limits.
- Rate limiting.
- Backpressure.
- Appropriate timeout policies.
- Safe retries where idempotency guarantees exist.

Payment retries should not be enabled solely as a generic HTTP resilience measure.

### Enhanced Observability

Extend the existing structured logging with:

- Distributed tracing.
- Request correlation.
- OpenTelemetry integration.
- Payment processing metrics.
- Bank response latency metrics.
- Bank error rates.
- Payment authorisation and decline rates.
- Operational dashboards and alerting.

### Security and Compliance

Additional security controls would include:

- Enforced TLS.
- Secure secrets management.
- Payment tokenisation.
- Infrastructure-level access controls.
- Security monitoring.
- Audit logging.
- Sensitive data retention policies.
- Vulnerability management.
- Appropriate PCI DSS compliance controls.

### Health Checks

Introduce application health checks and readiness checks.

These would provide additional operational visibility when deploying the gateway into containerised or orchestrated environments.

Acquiring bank dependency checks would need to be designed carefully to avoid unnecessary payment requests.

### API Contract Improvements

Potential improvements include:

- String-based payment status serialisation.
- String-based last four card digits.
- Consistent validation and error response contracts.
- Explicit API versioning.
- Enhanced OpenAPI documentation.
- Merchant request correlation identifiers.

Any contract changes would need to consider backward compatibility.

### Automated End-to-End Testing

Introduce a simulator-backed integration test suite.

This would exercise:

- Actual HTTP communication with the bank.
- Bank request serialisation.
- Bank response deserialisation.
- Configuration correctness.
- Authorised and declined payment outcomes.
- Bank unavailability.

Performance and load testing would also be introduced before considering production deployment.

---

## Conclusion

The implementation extends the original Checkout.com assessment template into a functional payment gateway with clearly separated responsibilities.

The solution provides:

- Payment submission and retrieval.
- Comprehensive payment validation.
- Acquiring bank integration.
- Bank response validation.
- Thread-safe payment persistence.
- Explicit payment outcomes.
- Technical failure handling.
- Configurable bank communication.
- Structured logging.
- Sensitive data protection.
- Unit and component test coverage.
- Automated continuous integration.

Throughout development, the focus has been on correctness, maintainability, reliability and testability while avoiding unnecessary architectural complexity.

Production concerns have been considered and documented, but infrastructure and functionality beyond the scope of the technical assessment have deliberately not been introduced.
