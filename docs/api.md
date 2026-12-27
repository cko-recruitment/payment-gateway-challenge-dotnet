# API Reference

Complete HTTP contract for the Payment Gateway API. When running locally in `Development` mode, interactive OpenAPI documentation is also available via Swagger UI (`/swagger`).

## Base URLs

| Environment | Base URL | Notes |
| --- | --- | --- |
| Docker Compose (default) | `http://localhost:5067` | Container listens on internal HTTP port `8080`, mapped to host `5067`. |
| Local `.NET SDK` (`dotnet run`) | `https://localhost:7092` | `http://localhost:5067` redirects to HTTPS (`307`). |

## Common Headers

| Header | Direction | Description |
| --- | --- | --- |
| `Content-Type` | Request | `application/json` (required for `POST` requests). |
| `X-Correlation-Id` | Request / Response | Optional client-supplied correlation ID echoed back in the response and attached to structured log scopes. Generated automatically if omitted. |

---

## 1. Process a Payment

`POST /api/Payments`

Validates the payment request, forwards valid requests to the acquiring bank simulator, persists `Authorized` / `Declined` payments with masked card details, and returns the payment summary.

### Request Schema (`PostPaymentRequest`)

Numeric fields use strict JSON deserialization (`JsonNumberHandling.Strict`) — quoted numbers (e.g., `"100"`) and decimals (e.g., `10.5`) are rejected.

| Field | Type | Required | Validation Rules |
| --- | --- | --- | --- |
| `cardNumber` | `string` | Yes | 14–19 ASCII digits only. Never stored, returned, or logged in full. |
| `expiryMonth` | `integer` | Yes | `1`–`12`. |
| `expiryYear` | `integer` | Yes | 4-digit year (`<= 9999`); combined `expiryMonth` + `expiryYear` must be in the current month or future (UTC). |
| `currency` | `string` | Yes | 3-character uppercase ISO 4217 code. Supported: `GBP`, `USD`, `EUR`. |
| `amount` | `integer` | Yes | Positive integer (`> 0`) in minor currency units (e.g., `1050` = £10.50). |
| `cvv` | `string` | Yes | 3–4 ASCII digits only. Never stored, returned, or logged. |

### Request Example

```json
{
  "cardNumber": "2222405343248877",
  "expiryMonth": 12,
  "expiryYear": 2028,
  "currency": "GBP",
  "amount": 1050,
  "cvv": "123"
}
```

### Response Schema (`PostPaymentResponse` — `200 OK`)

| Field | Type | Description |
| --- | --- | --- |
| `id` | `string` (UUID) | Unique payment identifier for subsequent retrieval. |
| `status` | `string` | `"Authorized"` or `"Declined"`. |
| `cardNumberLastFour` | `string` | Last 4 digits of the card number (preserves leading zeros, e.g., `"0015"`). |
| `expiryMonth` | `integer` | Card expiry month (`1`–`12`). |
| `expiryYear` | `integer` | Card expiry year. |
| `currency` | `string` | 3-character ISO 4217 currency code. |
| `amount` | `integer` | Payment amount in minor currency units. |

### Status Codes

| Status | Content-Type | Description |
| --- | --- | --- |
| `200 OK` | `application/json` | Payment processed by the acquiring bank (`Authorized` or `Declined`) and stored. |
| `400 Bad Request` | `application/json` | Request failed validation or JSON parsing (`Rejected` with structured `errors`). Bank is not called and payment is not stored. |
| `502 Bad Gateway` | `application/problem+json` | Acquiring bank returned `503`/non-success, invalid JSON, timed out, or was unreachable (`ProblemDetails`). Payment is not stored. |

### Response Examples

**`200 OK` — Authorized**
```json
{
  "id": "22490988-da33-4686-899d-4e6894c5d9f3",
  "status": "Authorized",
  "cardNumberLastFour": "8877",
  "expiryMonth": 12,
  "expiryYear": 2028,
  "currency": "GBP",
  "amount": 1050
}
```

**`200 OK` — Declined**
```json
{
  "id": "7f3c2d91-5a1e-4b88-9c0e-1d2e3f4a5b6c",
  "status": "Declined",
  "cardNumberLastFour": "8878",
  "expiryMonth": 12,
  "expiryYear": 2028,
  "currency": "USD",
  "amount": 500
}
```

**`400 Bad Request` — Rejected**
```json
{
  "status": "Rejected",
  "errors": [
    {
      "field": "cardNumber",
      "code": "CARD_NUMBER_INVALID_LENGTH",
      "message": "Card number must be between 14 and 19 characters long."
    },
    {
      "field": "currency",
      "code": "CURRENCY_UNSUPPORTED",
      "message": "Currency 'JPY' is not supported. Supported currencies: GBP, USD, EUR."
    }
  ]
}
```

**`502 Bad Gateway` — Acquiring Bank Unavailable (`ProblemDetails`)**
```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.6.3",
  "title": "Bad Gateway",
  "status": 502,
  "detail": "Acquiring bank is currently unavailable."
}
```

---

## 2. Retrieve a Payment

`GET /api/Payments/{id}`

Retrieves a previously processed (`Authorized` or `Declined`) payment by its GUID.

### Path Parameters

| Parameter | Type | Description |
| --- | --- | --- |
| `id` | `string` (UUID) | Payment identifier returned by `POST /api/Payments`. |

### Status Codes

| Status | Content-Type | Description |
| --- | --- | --- |
| `200 OK` | `application/json` | Payment found (`GetPaymentResponse`, same fields as `PostPaymentResponse`). |
| `404 Not Found` | — | No payment exists with the specified `id`. |

---

## 3. Health Check

`GET /health`

Liveness/readiness probe endpoint returning `200 OK` (`text/plain`: `Healthy`).

---

## Validation Error Codes

All `400 Bad Request` responses return `{ "status": "Rejected", "errors": [{ "field", "code", "message" }] }` with stable machine-readable codes defined in `Validation/ValidationErrorCodes.cs`:

| Code | Field | Condition |
| --- | --- | --- |
| `REQUEST_REQUIRED` | `request` | Request object is `null`. |
| `INVALID_PAYLOAD` | `request` | Empty body or malformed JSON syntax. |
| `INVALID_FIELD_FORMAT` | `<field>` | Field value cannot be deserialized to its expected type (e.g., string or decimal for `amount`). |
| `CARD_NUMBER_REQUIRED` | `cardNumber` | Missing, empty, or whitespace. |
| `CARD_NUMBER_INVALID_LENGTH` | `cardNumber` | Length is outside `14`–`19` characters. |
| `CARD_NUMBER_NOT_NUMERIC` | `cardNumber` | Contains non-ASCII-digit characters. |
| `EXPIRY_MONTH_REQUIRED` | `expiryMonth` | Missing (`null`). |
| `EXPIRY_MONTH_OUT_OF_RANGE` | `expiryMonth` | Value is outside `1`–`12`. |
| `EXPIRY_YEAR_REQUIRED` | `expiryYear` | Missing (`null`). |
| `EXPIRY_YEAR_INVALID_FORMAT` | `expiryYear` | Value exceeds 4 digits (`> 9999`). |
| `CARD_EXPIRED` | `expiryDate` / `expiryYear` | Expiry month + year is in the past (before current UTC month). |
| `CURRENCY_REQUIRED` | `currency` | Missing, empty, or whitespace. |
| `CURRENCY_INVALID_LENGTH` | `currency` | Length is not exactly 3 characters. |
| `CURRENCY_UNSUPPORTED` | `currency` | Not one of `GBP`, `USD`, `EUR` (case-sensitive). |
| `AMOUNT_REQUIRED` | `amount` | Missing (`null`). |
| `AMOUNT_MUST_BE_POSITIVE` | `amount` | Value is `<= 0`. |
| `CVV_REQUIRED` | `cvv` | Missing, empty, or whitespace. |
| `CVV_INVALID_LENGTH` | `cvv` | Length is not `3` or `4` characters. |
| `CVV_NOT_NUMERIC` | `cvv` | Contains non-ASCII-digit characters. |

---

## Sample Requests (`curl`)

> These examples target `http://localhost:5067` (Docker Compose default). When running locally with `dotnet run`, HTTPS redirection is enabled, so target `https://localhost:7092` (with `-k` for the local dev certificate).

```bash
# 1. Authorized (odd last digit)
curl -X POST http://localhost:5067/api/Payments \
  -H "Content-Type: application/json" \
  -H "X-Correlation-Id: demo-authorized-1" \
  -d '{"cardNumber":"2222405343248877","expiryMonth":12,"expiryYear":2028,"currency":"GBP","amount":1050,"cvv":"123"}'

# 2. Declined (even non-zero last digit)
curl -X POST http://localhost:5067/api/Payments \
  -H "Content-Type: application/json" \
  -d '{"cardNumber":"2222405343248878","expiryMonth":12,"expiryYear":2028,"currency":"USD","amount":500,"cvv":"123"}'

# 3. Rejected (validation error -> 400)
curl -X POST http://localhost:5067/api/Payments \
  -H "Content-Type: application/json" \
  -d '{"cardNumber":"123","expiryMonth":13,"expiryYear":2020,"currency":"JPY","amount":0,"cvv":"1"}'

# 4. Bank unavailable (last digit 0 -> 502)
curl -X POST http://localhost:5067/api/Payments \
  -H "Content-Type: application/json" \
  -d '{"cardNumber":"2222405343248870","expiryMonth":12,"expiryYear":2028,"currency":"EUR","amount":100,"cvv":"123"}'

# 5. Retrieve payment by ID
curl http://localhost:5067/api/Payments/<payment-id>

# 6. Health check
curl http://localhost:5067/health
```
