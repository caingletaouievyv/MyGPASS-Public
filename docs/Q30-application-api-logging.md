# Q30 – Application and API logging evidence

This guide describes the application logging that is implemented in this repository. It does not include captured console output, screenshots, Azure configuration, retention settings, or access-control evidence. Those items have to be collected from a running local API and from the infrastructure owner.

## 1. Audit logging

Structured audit events are written with the application logger. Each event below includes `Action`, `Outcome`, `ReasonCode`, and `Utc`. Actor and target identifiers are included only when the application already knows them. Passwords, tokens, email addresses, and payment credentials are not written in these messages.

| Event | Outcome | Reason code | Source |
| --- | --- | --- | --- |
| Login | Success | `Authenticated` | `backend/MyGPASS.Api/Services/AuthService.cs`, `LoginAsync` |
| Login | Failed | `InvalidCredentials`, `InactiveAccount`, or `EmailNotVerified` | `AuthService.LoginAsync` |
| Registration | Success | `UserCreated` | `AuthService.RegisterAsync` |
| Registration | Failed | `DuplicateAccount` | `AuthService.RegisterAsync` |
| Booking creation | Success | `BookingCreated` | `backend/MyGPASS.Api/Services/BookingService.cs`, private `CreateBookingAsync` |
| Payment confirmation | Success | `PaymentConfirmed` | `backend/MyGPASS.Api/Services/PaymentService.cs`, `ConfirmPaymentAsync` |
| Payment confirmation | Failed | `PaymentNotFound`, `InvalidPaymentState`, `ConcurrencyConflict`, `UnauthorizedAccess`, or `GuestAccessDenied` | `PaymentService` |
| Email verification | Success or Failed | `EmailVerified`, `InvalidOrUsedToken`, `ExpiredToken`, `UserNotFound`, or `UnexpectedError` | `AuthService.VerifyEmailAsync` |
| Forgot password | Success or Failed | `ResetRequested`, `UnknownAccount`, `EmailNotSent`, or `UnexpectedError` | `AuthService.ForgotPasswordAsync` |
| Password reset | Success or Failed | `PasswordReset`, `InvalidOrUsedToken`, `ExpiredToken`, `UserNotFound`, or `UnexpectedError` | `AuthService.ResetPasswordAsync` |

Booking creation records `ActorUserId`, `TargetBookingId`, and `PaymentId`. Payment events record `ActorUserId` when the caller is a signed-in user, plus `PaymentId` and `BookingId` when those values are known. Guest booking creation uses the same booking event with a null actor. A payment owned by another user is logged as `UnauthorizedAccess` and is not confirmed.

Unexpected failures in email verification, forgot-password, password reset, and SMTP send are logged as `UnexpectedError` with the action name and UTC time. The caught exception object is not passed to the logger.

## 2. API request and status logging

`backend/MyGPASS.Api/Middleware/RequestLoggingMiddleware.cs` is registered in `backend/MyGPASS.Api/Program.cs` before the exception handler. For each HTTP request it records:

- `Action` = `HttpRequest`
- `Outcome` = `Success` for status codes below 400, otherwise `Failed`
- HTTP method
- Request path only. The query string is not included.
- Response status code
- Duration in milliseconds
- `TraceId` from `HttpContext.TraceIdentifier`
- `ActorUserId` only when the request is authenticated and the name-identifier or `sub` claim is a numeric user id
- UTC timestamp

The middleware does not read or write passwords, JWTs, `Authorization` or `Cookie` headers, API keys, request or response bodies, or other headers.

`backend/MyGPASS.Api/Middleware/GlobalExceptionHandler.cs` still returns a generic problem response with status 500. Its log records the HTTP method, path, status code, exception type name, trace id, and UTC time. It does not record the exception message or stack trace.

## 3. Run the API locally

From `backend`:

```powershell
Copy-Item MyGPASS.Api/appsettings.example.json MyGPASS.Api/appsettings.Development.json
dotnet run --launch-profile http --project MyGPASS.Api/MyGPASS.Api.csproj
```

The HTTP profile listens on `http://localhost:5000`. Tracked logging configuration is in `backend/MyGPASS.Api/appsettings.example.json`: default level `Information`, and `Microsoft.AspNetCore` level `Warning`. The local `appsettings.Development.json` file is gitignored. This repository does not enable or verify Azure App Service logging.

Leave `Jwt:SigningKey` unset for a one-run Development key, or set a private key of at least 32 bytes with User Secrets. Do not put that key in a tracked file. A newly registered account cannot log in until `IsEmailVerified` is true. For a local database only, the backend README describes marking a demo account verified. Do not run that update against a shared or deployed database.

## 4. Generate the audit events

Use the running API. Do not paste passwords, tokens, or connection strings into the evidence pack. Watch the API console while performing these calls.

Successful login: register a local user, mark that local account’s email verified, then `POST /api/Auth/login` with the correct mobile number and password. The console should show `Action=Login`, `Outcome=Success`, `ReasonCode=Authenticated`, followed by `Action=HttpRequest` with status 200.

Failed login: `POST /api/Auth/login` with a wrong password. The console should show `Action=Login`, `Outcome=Failed`, `ReasonCode=InvalidCredentials`, and an HTTP request log with a non-success status. The password must not appear.

Booking creation: sign in, then `POST /api/Bookings` with a valid route, vessel visit, departure, and passenger count from the local fictional schedule. The console should show `Action=CreateBooking`, `Outcome=Success`, `ReasonCode=BookingCreated`, with a booking id and payment id.

Payment confirmation: as the booking owner, `POST /api/Payments/{paymentId}/demo-confirm`. The console should show `Action=ConfirmPayment`, `Outcome=Success`, `ReasonCode=PaymentConfirmed`. Repeating the call for another user’s payment id should show `ReasonCode=UnauthorizedAccess`, HTTP status 404, and the payment should remain unconfirmed.

## 5. Capture console screenshots

1. Start the API with the command in section 3 and keep that console visible.
2. Perform one action from section 4.
3. Screenshot the console lines for that action before the next action scrolls them away.
4. Check the screenshot before saving it. It must show the action, outcome, reason code, and UTC time. It must not show a password, JWT, `Authorization` header, cookie, query-string secret, request body, or connection string.
5. Repeat separately for successful login, failed login, booking creation, and payment confirmation.
6. For request logging, include one success line and one failed line showing method, path without a query string, status code, duration, and trace id.

Do not invent or paste sample log text into the assessment if the screenshot is missing. The screenshot has to come from this run.

## 6. Infrastructure evidence still required

Application code does not prove the following. The infrastructure owner needs to supply current evidence for the deployed environment:

- Whether Azure App Service application logging, HTTP logging, or diagnostic settings are enabled.
- The log destination, such as the filesystem, blob storage, or Log Analytics.
- Retention period and how long logs are kept.
- Who can read, export, and delete the logs.
- Whether production log level is `Information` for the application and does not drop these events.
- Whether platform access logs are separate from this application’s console output.
- Clock synchronization used for the UTC timestamps.
- Confirmation that deployed settings do not raise framework request logging to a level that records headers or bodies.

Record the source of each answer, the date it was checked, and a screenshot or export from the Azure resource. Do not mark any of those controls complete from this repository alone.
