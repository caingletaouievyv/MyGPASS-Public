using System.Net;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using MyGPASS.Api.Data;
using MyGPASS.Api.DTOs.Auth;
using MyGPASS.Api.DTOs.Bookings;
using MyGPASS.Api.DTOs.Payments;
using MyGPASS.Api.Middleware;
using MyGPASS.Api.Models;
using MyGPASS.Api.Models.Schedule;
using MyGPASS.Api.Services;
using MyGPASS.Api.Services.Interfaces;
using Xunit;

namespace MyGPASS.Api.Tests;

public class LoggingTests
{
    [Fact]
    public async Task LoginAsync_LogsSuccessAndFailureWithoutPassword()
    {
        await using var context = CreateContext();
        var logs = new LogCapture();
        var service = CreateAuthService(context, logs.CreateLogger<AuthService>());
        const string password = "Password123!";
        var user = new User
        {
            MobileNumber = "09170000001",
            Email = "logged-in@example.com",
            FirstName = "Log",
            LastName = "User",
            IsActive = true,
            IsEmailVerified = true,
            PasswordHash = new PasswordHasher<User>().HashPassword(null!, password),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        context.Users.Add(user);
        await context.SaveChangesAsync();

        var success = await service.LoginAsync(new UserLoginRequestDto
        {
            MobileNumber = user.MobileNumber,
            Password = password
        });
        var failure = await service.LoginAsync(new UserLoginRequestDto
        {
            MobileNumber = user.MobileNumber,
            Password = "wrong-password"
        });

        Assert.NotNull(success);
        Assert.Null(failure);
        AssertLog(logs, "Login", "Success", "Authenticated", user.UserId.ToString());
        var failedLogin = AssertLog(logs, "Login", "Failed", "InvalidCredentials");
        Assert.Contains($"TargetUserId={user.UserId}", failedLogin.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(logs.Entries, entry =>
            entry.Message.Contains(password, StringComparison.Ordinal) ||
            entry.Message.Contains("wrong-password", StringComparison.Ordinal) ||
            entry.Exception is not null);
    }

    [Fact]
    public async Task RegisterAsync_LogsCreatedAndDuplicateAccountWithoutCredentials()
    {
        await using var context = CreateContext();
        var logs = new LogCapture();
        var service = CreateAuthService(context, logs.CreateLogger<AuthService>());
        var request = new UserRegisterRequestDto
        {
            MobileNumber = "09170000002",
            Email = "new-person@example.com",
            FirstName = "New",
            LastName = "Person",
            Password = "Password123!"
        };

        await service.RegisterAsync(request);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RegisterAsync(request));

        AssertLog(logs, "Register", "Success", "UserCreated");
        AssertLog(logs, "Register", "Failed", "DuplicateAccount");
        Assert.DoesNotContain(logs.Entries, entry =>
            entry.Message.Contains(request.Password, StringComparison.Ordinal) ||
            entry.Message.Contains(request.Email, StringComparison.Ordinal) ||
            entry.Exception is not null);
    }

    [Fact]
    public async Task CreateBookingAsync_LogsBookingAndPaymentReference()
    {
        await using var context = CreateContext();
        var logs = new LogCapture();
        var payments = new FakePaymentService();
        var service = new BookingService(context, payments, logs.CreateLogger<BookingService>());
        var origin = new Port { Name = "Demo Port A" };
        var destination = new Port { Name = "Demo Port B" };
        var shippingLine = new ShippingLine { Name = "Example Shipping Line" };
        var vessel = new Vessel { Name = "Demo Vessel", ShippingLine = shippingLine };
        var visit = new VesselVisit
        {
            OriginPort = origin,
            DestinationPort = destination,
            Vessel = vessel,
            DayOfDeparture = "Daily",
            EstimatedTimeOfDeparture = new TimeSpan(8, 0, 0)
        };
        context.AddRange(origin, destination, shippingLine, vessel, visit);
        await context.SaveChangesAsync();

        var result = await service.CreateBookingAsync(15, new BookingCreateRequestDto
        {
            OriginPortId = origin.PortId,
            DestinationPortId = destination.PortId,
            ShippingLineId = shippingLine.ShippingLineId,
            VesselVisitId = visit.VesselVisitId,
            DepartureAt = DateTime.UtcNow.Date.AddDays(1),
            PassengerCount = 1
        });

        var entry = AssertLog(logs, "CreateBooking", "Success", "BookingCreated", "15");
        Assert.Contains($"TargetBookingId={result.BookingId}", entry.Message, StringComparison.Ordinal);
        Assert.Contains("PaymentId=123", entry.Message, StringComparison.Ordinal);
        Assert.Contains("Utc=", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConfirmPaymentForUserAsync_LogsOwnershipFailureWithoutConfirming()
    {
        await using var context = CreateContext();
        var logs = new LogCapture();
        var booking = new Booking
        {
            BookingReference = "B-LOG-OTHER",
            Status = "Pending",
            UserId = 84,
            PassengerCount = 1,
            TotalAmount = 31m,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        var payment = new Payment
        {
            Booking = booking,
            MerchantTransId = "GTI-LOG-OTHER",
            Amount = 31m,
            Currency = "PHP",
            PaymentStatus = "INIT",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        context.Payments.Add(payment);
        await context.SaveChangesAsync();

        var exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            new PaymentService(context, new QRCodeService(context), logs.CreateLogger<PaymentService>())
                .ConfirmPaymentForUserAsync(42, payment.PaymentId));

        Assert.Equal("Payment was not found.", exception.Message);
        Assert.Equal("INIT", (await context.Payments.SingleAsync()).PaymentStatus);
        var entry = AssertLog(logs, "ConfirmPayment", "Failed", "UnauthorizedAccess", "42");
        Assert.Contains($"PaymentId={payment.PaymentId}", entry.Message, StringComparison.Ordinal);
        Assert.Contains($"BookingId={payment.BookingId}", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExampleLogging_KeepsFrameworkRequestLogsAtWarning()
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(FindApiProjectDirectory(), "appsettings.example.json"))
            .Build();

        Assert.Equal("Information", configuration["Logging:LogLevel:Default"]);
        Assert.Equal("Warning", configuration["Logging:LogLevel:Microsoft.AspNetCore"]);
    }

    [Fact]
    public async Task RequestLogging_RecordsMetadataAndOmitsSensitiveRequestData()
    {
        var logs = new LogCapture();
        await using var server = await CreateServerAsync(logs);

        using var secretRequest = new HttpRequestMessage(HttpMethod.Get, "/api/Auth/login?password=Secret123&access_token=jwt-value");
        secretRequest.Headers.TryAddWithoutValidation("Authorization", "Bearer secret-token");
        secretRequest.Headers.TryAddWithoutValidation("Cookie", "session=secret-cookie");
        using var missing = await server.Client.SendAsync(secretRequest);

        using var identified = new HttpRequestMessage(HttpMethod.Get, "/ok");
        identified.Headers.TryAddWithoutValidation("X-Test-User", "42");
        using var success = await server.Client.SendAsync(identified);

        using var emailIdentity = new HttpRequestMessage(HttpMethod.Get, "/ok");
        emailIdentity.Headers.TryAddWithoutValidation("X-Test-User", "person@example.com");
        using var emailResponse = await server.Client.SendAsync(emailIdentity);

        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
        Assert.Equal(HttpStatusCode.OK, emailResponse.StatusCode);

        var failed = AssertRequest(logs, "GET", "/api/Auth/login", 404);
        Assert.Contains("Outcome=Failed", failed.Message, StringComparison.Ordinal);
        Assert.Contains("TraceId=", failed.Message, StringComparison.Ordinal);
        Assert.Contains("DurationMs=", failed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("?", failed.Message, StringComparison.Ordinal);

        var identifiedLog = Assert.Single(logs.Entries, entry =>
            entry.Message.Contains("Action=HttpRequest", StringComparison.Ordinal) &&
            entry.Message.Contains("ActorUserId=42", StringComparison.Ordinal));
        Assert.Contains("Path=/ok", identifiedLog.Message, StringComparison.Ordinal);
        Assert.Contains("StatusCode=200", identifiedLog.Message, StringComparison.Ordinal);
        Assert.Contains("Outcome=Success", identifiedLog.Message, StringComparison.Ordinal);

        var combined = string.Join('\n', logs.Entries.Select(entry => entry.Message));
        Assert.DoesNotContain("Secret123", combined, StringComparison.Ordinal);
        Assert.DoesNotContain("jwt-value", combined, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-token", combined, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-cookie", combined, StringComparison.Ordinal);
        Assert.DoesNotContain("person@example.com", combined, StringComparison.Ordinal);
        Assert.DoesNotContain("Authorization", combined, StringComparison.Ordinal);
        Assert.All(logs.Entries, entry => Assert.Null(entry.Exception));
    }

    [Fact]
    public async Task UnhandledException_LogsTypeAndReturnsSanitizedProblem()
    {
        var logs = new LogCapture();
        await using var server = await CreateServerAsync(logs);

        using var response = await server.Client.GetAsync("/boom");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("An unexpected error occurred.", body, StringComparison.Ordinal);
        Assert.DoesNotContain("SuperSecret", body, StringComparison.Ordinal);

        var requestLog = AssertRequest(logs, "GET", "/boom", 500);
        Assert.Contains("Outcome=Failed", requestLog.Message, StringComparison.Ordinal);
        var errorLog = Assert.Single(logs.Entries, entry => entry.Message.Contains("Action=UnhandledException", StringComparison.Ordinal));
        Assert.Contains("ExceptionType=InvalidOperationException", errorLog.Message, StringComparison.Ordinal);
        Assert.Contains("TraceId=", errorLog.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("SuperSecret", errorLog.Message, StringComparison.Ordinal);
        Assert.Null(errorLog.Exception);
    }

    private static CapturedLog AssertLog(LogCapture logs, string action, string outcome, string reasonCode, string? actorUserId = null)
    {
        var entry = Assert.Single(logs.Entries, candidate =>
            candidate.Message.Contains($"Action={action}", StringComparison.Ordinal) &&
            candidate.Message.Contains($"Outcome={outcome}", StringComparison.Ordinal) &&
            candidate.Message.Contains($"ReasonCode={reasonCode}", StringComparison.Ordinal));
        Assert.Contains("Utc=", entry.Message, StringComparison.Ordinal);
        if (actorUserId is not null)
        {
            Assert.Contains($"ActorUserId={actorUserId}", entry.Message, StringComparison.Ordinal);
        }

        return entry;
    }

    private static CapturedLog AssertRequest(LogCapture logs, string method, string path, int statusCode)
        => Assert.Single(logs.Entries, entry =>
            entry.Message.Contains("Action=HttpRequest", StringComparison.Ordinal) &&
            entry.Message.Contains($"Method={method}", StringComparison.Ordinal) &&
            entry.Message.Contains($"Path={path}", StringComparison.Ordinal) &&
            entry.Message.Contains($"StatusCode={statusCode}", StringComparison.Ordinal));

    private static AuthService CreateAuthService(MyGPASSDbContext context, ILogger<AuthService> logger)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] = "MyGPASS.Api",
                ["Jwt:Audience"] = "MyGPASS.Client",
                ["Jwt:ExpirationMinutes"] = "60",
                ["Frontend:BaseUrl"] = "http://localhost:4200"
            })
            .Build();

        return new AuthService(
            context,
            new PasswordHasher<User>(),
            configuration,
            new ApplicationSettingsService(context, configuration),
            new StubEmailService(),
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes("this_is_a_test_signing_key_1234567890")),
            logger);
    }

    private static string FindApiProjectDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var projectDirectory = Path.Combine(directory.FullName, "MyGPASS.Api");
            if (File.Exists(Path.Combine(projectDirectory, "appsettings.example.json")))
            {
                return projectDirectory;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("appsettings.example.json was not found from the test output directory.");
    }

    private static MyGPASSDbContext CreateContext()
        => new(new DbContextOptionsBuilder<MyGPASSDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static async Task<TestServer> CreateServerAsync(LogCapture logs)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(LoggingTests).Assembly.GetName().Name,
            EnvironmentName = "Testing"
        });
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(logs);
        builder.Logging.SetMinimumLevel(LogLevel.Information);
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.Services.AddProblemDetails();
        builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        var app = builder.Build();
        app.UseRequestLogging();
        app.UseExceptionHandler();
        app.Use(async (context, next) =>
        {
            if (context.Request.Headers.TryGetValue("X-Test-User", out var userId))
            {
                context.User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, userId.ToString())],
                    "Test"));
            }

            await next(context);
        });
        app.MapGet("/ok", () => Results.Ok());
        app.MapGet("/boom", (HttpContext _) =>
        {
            throw new InvalidOperationException("password=SuperSecret");
        });
        await app.StartAsync();
        return new TestServer(app, new HttpClient { BaseAddress = new Uri(app.Urls.Single()) });
    }

    private sealed class TestServer(WebApplication app, HttpClient client) : IAsyncDisposable
    {
        public HttpClient Client { get; } = client;

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    private sealed class StubEmailService : IEmailService
    {
        public Task<bool> SendEmailAsync(string recipientEmail, string subject, string htmlBody)
            => Task.FromResult(true);
    }

    private sealed class FakePaymentService : IPaymentService
    {
        public long BookingId { get; private set; }

        public Task<PaymentResponseDto> CreatePaymentAsync(long bookingId, decimal amount, string merchantTransId)
        {
            BookingId = bookingId;
            return Task.FromResult(new PaymentResponseDto
            {
                PaymentId = 123,
                BookingId = bookingId,
                Amount = amount,
                MerchantTransId = merchantTransId,
                Currency = "PHP",
                PaymentStatus = "INIT",
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });
        }

        public Task<PaymentResponseDto> ConfirmPaymentAsync(long paymentId, long? actorUserId = null)
            => throw new NotImplementedException();

        public Task<PaymentResponseDto> ConfirmPaymentForUserAsync(long userId, long paymentId)
            => throw new NotImplementedException();

        public Task<PaymentResponseDto> ConfirmPaymentForGuestAsync(long paymentId, string guestAccessToken)
            => throw new NotImplementedException();
    }

    private sealed class LogCapture : ILoggerProvider
    {
        private readonly Lock _gate = new();
        public List<CapturedLog> Entries { get; } = [];

        public ILogger CreateLogger(string categoryName) => new Logger(this);

        public ILogger<T> CreateLogger<T>() => new TypedLogger<T>(CreateLogger(typeof(T).FullName ?? typeof(T).Name));

        public void Dispose()
        {
        }

        private void Add(CapturedLog entry)
        {
            lock (_gate)
            {
                Entries.Add(entry);
            }
        }

        private sealed class Logger(LogCapture capture) : ILogger
        {
            public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                capture.Add(new CapturedLog(formatter(state, exception), exception));
            }
        }

        private sealed class TypedLogger<T>(ILogger inner) : ILogger<T>
        {
            public IDisposable BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state)!;

            public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
                => inner.Log(logLevel, eventId, state, exception, formatter);
        }

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose()
            {
            }
        }
    }

    private sealed record CapturedLog(string Message, Exception? Exception);
}
