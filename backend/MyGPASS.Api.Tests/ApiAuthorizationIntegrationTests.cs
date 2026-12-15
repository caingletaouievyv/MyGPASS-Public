using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using MyGPASS.Api.Controllers;
using MyGPASS.Api.Data;
using MyGPASS.Api.DTOs.Auth;
using MyGPASS.Api.DTOs.Bookings;
using MyGPASS.Api.DTOs.Payments;
using MyGPASS.Api.DTOs.Ports;
using MyGPASS.Api.DTOs.QRCodes;
using MyGPASS.Api.DTOs.ShippingLines;
using MyGPASS.Api.DTOs.Users;
using MyGPASS.Api.DTOs.Vessels;
using MyGPASS.Api.DTOs.VesselVisits;
using MyGPASS.Api.Extensions;
using MyGPASS.Api.Models;
using MyGPASS.Api.Security;
using MyGPASS.Api.Services;
using MyGPASS.Api.Services.Interfaces;
using Xunit;

namespace MyGPASS.Api.Tests;

public class ApiAuthorizationIntegrationTests
{
    private const string SigningKey = "this_is_a_test_signing_key_1234567890";
    private const string Issuer = "GTIPass.Api";
    private const string Audience = "GTIPass.Client";

    [Fact]
    public async Task ProtectedEndpoint_WithoutToken_Returns401()
    {
        await using var app = await CreateAppAsync();
        using var response = await app.Client.GetAsync("/api/bookings/mine");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ProtectedEndpoint_WithValidToken_AllowsAccess()
    {
        await using var app = await CreateAppAsync();
        await SeedUserAsync(app.Services, 42);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/bookings/mine");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken(42));

        using var response = await app.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task AnonymousAuthAndReferenceEndpoints_DoNotRequireJwt()
    {
        await using var app = await CreateAppAsync();

        using var login = await app.Client.PostAsJsonAsync("/api/Auth/login", new UserLoginRequestDto { MobileNumber = "09170000000", Password = "Password123!" });
        using var register = await app.Client.PostAsJsonAsync("/api/Auth/register", new UserRegisterRequestDto { MobileNumber = "09170000001", Email = "anon@example.com", FirstName = "A", LastName = "B", Password = "Password123!" });
        using var forgot = await app.Client.PostAsJsonAsync("/api/Auth/forgot-password", new ForgotPasswordRequestDto { Email = "anon@example.com" });
        using var verify = await app.Client.PostAsJsonAsync("/api/Auth/verify-email", new VerifyEmailRequestDto { Token = "token" });
        using var reset = await app.Client.PostAsJsonAsync("/api/Auth/reset-password", new ResetPasswordRequestDto { Token = "token", NewPassword = "Password123!" });
        using var ports = await app.Client.GetAsync("/api/Ports");
        using var shippingLines = await app.Client.GetAsync("/api/ShippingLines");
        using var vessels = await app.Client.GetAsync("/api/Vessels");
        using var vesselVisits = await app.Client.GetAsync("/api/VesselVisits");
        using var version = await app.Client.GetAsync("/api/version");

        Assert.NotEqual(HttpStatusCode.Unauthorized, login.StatusCode);
        Assert.NotEqual(HttpStatusCode.Unauthorized, register.StatusCode);
        Assert.NotEqual(HttpStatusCode.Unauthorized, forgot.StatusCode);
        Assert.NotEqual(HttpStatusCode.Unauthorized, verify.StatusCode);
        Assert.NotEqual(HttpStatusCode.Unauthorized, reset.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ports.StatusCode);
        Assert.Equal(HttpStatusCode.OK, shippingLines.StatusCode);
        Assert.Equal(HttpStatusCode.OK, vessels.StatusCode);
        Assert.Equal(HttpStatusCode.OK, vesselVisits.StatusCode);
        Assert.Equal(HttpStatusCode.OK, version.StatusCode);
    }

    [Fact]
    public async Task GuestBookingEndpoint_RemainsAnonymous_AndReachesService()
    {
        await using var app = await CreateAppAsync();

        using var response = await app.Client.PostAsJsonAsync("/api/Bookings/guest", new BookingCreateRequestDto
        {
            OriginPortId = 1,
            DestinationPortId = 2,
            ShippingLineId = 3,
            VesselVisitId = 4,
            DepartureAt = DateTime.UtcNow.Date.AddDays(1),
            PassengerCount = 1
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GuestPaymentAndQrEndpoints_WithoutJwt_ReachGuestValidation_Not401()
    {
        await using var app = await CreateAppAsync();

        using var payment = await app.Client.PostAsync("/api/Payments/999/guest-demo-confirm", content: null);
        using var qr = await app.Client.GetAsync("/api/QRCodes/guest/booking/999");

        Assert.Equal(HttpStatusCode.NotFound, payment.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, qr.StatusCode);
    }

    [Fact]
    public async Task UserCannotConfirmOrReadAnotherUsersResources_AndNoStateIsChanged()
    {
        await using var app = await CreateAppAsync(seedOwnershipData: true);
        await SeedUserAsync(app.Services, 42);

        using var confirmRequest = new HttpRequestMessage(HttpMethod.Post, "/api/Payments/1/demo-confirm");
        confirmRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken(42));
        using var confirmResponse = await app.Client.SendAsync(confirmRequest);

        using var qrRequest = new HttpRequestMessage(HttpMethod.Get, "/api/QRCodes/booking/1");
        qrRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken(42));
        using var qrResponse = await app.Client.SendAsync(qrRequest);

        Assert.Equal(HttpStatusCode.NotFound, confirmResponse.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, qrResponse.StatusCode);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MyGPASSDbContext>();
        var payment = await db.Payments.Include(p => p.Booking).SingleAsync(p => p.PaymentId == 1);
        Assert.Equal("INIT", payment.PaymentStatus);
        Assert.Equal("Pending", payment.Booking.Status);
        Assert.Null(payment.PaidAt);
    }

    [Fact]
    public async Task GuestPaymentEndpoint_EnforcesConfiguredRateLimit()
    {
        await using var app = await CreateAppAsync();

        HttpResponseMessage? rejected = null;
        for (var i = 0; i < 11; i++)
        {
            var response = await app.Client.PostAsync("/api/Payments/999/guest-demo-confirm", content: null);
            if (i < 10)
            {
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                response.Dispose();
            }
            else
            {
                rejected = response;
            }
        }

        Assert.NotNull(rejected);
        Assert.Equal((HttpStatusCode)429, rejected!.StatusCode);
        Assert.True(rejected.Headers.TryGetValues("Retry-After", out var values));
        Assert.True(int.TryParse(values!.Single(), out var retryAfter));
        Assert.InRange(retryAfter, 1, 900);
        rejected.Dispose();
    }

    [Fact]
    public async Task GuestQrEndpoint_EnforcesConfiguredRateLimit()
    {
        await using var app = await CreateAppAsync();

        HttpResponseMessage? rejected = null;
        for (var i = 0; i < 31; i++)
        {
            var response = await app.Client.GetAsync("/api/QRCodes/guest/booking/999");
            if (i < 30)
            {
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                response.Dispose();
            }
            else
            {
                rejected = response;
            }
        }

        Assert.NotNull(rejected);
        Assert.Equal((HttpStatusCode)429, rejected!.StatusCode);
        Assert.True(rejected.Headers.TryGetValues("Retry-After", out var values));
        Assert.True(int.TryParse(values!.Single(), out var retryAfter));
        Assert.InRange(retryAfter, 1, 900);
        rejected.Dispose();
    }

    private static string CreateToken(long userId)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            issuer: Issuer,
            audience: Audience,
            claims:
            [
                new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                new Claim(JwtRegisteredClaimNames.Sub, userId.ToString())
            ],
            expires: DateTime.UtcNow.AddMinutes(30),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static async Task SeedUserAsync(IServiceProvider services, long userId)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MyGPASSDbContext>();
        if (await db.Users.AnyAsync(u => u.UserId == userId)) return;
        db.Users.Add(new User
        {
            UserId = userId,
            MobileNumber = $"0917{userId:0000000}",
            FirstName = "Test",
            LastName = "User",
            Email = $"user{userId}@example.com",
            PasswordHash = "not-returned",
            Role = "User",
            IsActive = true,
            IsEmailVerified = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private static async Task<TestApp> CreateAppAsync(bool seedOwnershipData = false)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:SigningKey"] = SigningKey,
                ["Jwt:Issuer"] = Issuer,
                ["Jwt:Audience"] = Audience,
                ["Cors:AllowedOrigins:0"] = "http://localhost:4200"
            })
            .Build();
        var dbName = $"q47-{Guid.NewGuid()}";

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ApiAuthorizationIntegrationTests).Assembly.GetName().Name,
            EnvironmentName = "Testing"
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton<IConfiguration>(configuration);
        builder.Services.AddControllers().AddApplicationPart(typeof(AuthController).Assembly);
        builder.Services.AddDbContext<MyGPASSDbContext>(options => options.UseInMemoryDatabase(dbName));
        builder.Services.AddApiSecurity(configuration, new TestHostEnvironment());
        builder.Services.AddAuthenticationRateLimiting();
        builder.Services.AddScoped<IAuthService, FakeAuthService>();
        builder.Services.AddScoped<IBookingService, FakeBookingService>();
        builder.Services.AddScoped<IPortService, FakePortService>();
        builder.Services.AddScoped<IShippingLineService, FakeShippingLineService>();
        builder.Services.AddScoped<IVesselService, FakeVesselService>();
        builder.Services.AddScoped<IVesselVisitService, FakeVesselVisitService>();

        if (seedOwnershipData)
        {
            builder.Services.AddScoped<IPaymentService, PaymentService>();
            builder.Services.AddScoped<IQRCodeService, QRCodeService>();
        }
        else
        {
            builder.Services.AddScoped<IPaymentService, FakePaymentService>();
            builder.Services.AddScoped<IQRCodeService, FakeQRCodeService>();
        }

        var app = builder.Build();
        app.UseRouting();
        app.UseApiCors();
        app.UseRateLimiter();
        app.UseApiSecurity();
        app.MapControllers();

        if (seedOwnershipData)
        {
            await SeedOwnershipDataAsync(app.Services);
        }

        app.Urls.Clear();
        app.Urls.Add("http://127.0.0.1:0");
        await app.StartAsync();
        return new TestApp(app, new HttpClient { BaseAddress = new Uri(app.Urls.Single()) }, app.Services);
    }

    private static async Task SeedOwnershipDataAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MyGPASSDbContext>();

        var owner = new User
        {
            UserId = 100,
            MobileNumber = "09170000100",
            FirstName = "Owner",
            LastName = "User",
            Email = "owner@example.com",
            PasswordHash = "hash",
            Role = "User",
            IsActive = true,
            IsEmailVerified = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        var booking = new Booking
        {
            BookingId = 1,
            UserId = owner.UserId,
            BookingReference = "B-OWNER-1",
            Status = "Pending",
            PassengerCount = 1,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        var payment = new Payment
        {
            PaymentId = 1,
            BookingId = 1,
            Booking = booking,
            MerchantTransId = "M-1",
            Amount = 31m,
            Currency = "PHP",
            PaymentStatus = "INIT",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        var qr = new QRCode
        {
            QRCodeId = 1,
            BookingId = 1,
            Booking = booking,
            PassengerNumber = 1,
            QRCodeValue = "QR-OWNER-1",
            Status = "Active",
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddHours(1)
        };

        db.Users.Add(owner);
        db.Bookings.Add(booking);
        db.Payments.Add(payment);
        db.QRCodes.Add(qr);
        await db.SaveChangesAsync();
    }

    private sealed class TestApp(WebApplication app, HttpClient client, IServiceProvider services) : IAsyncDisposable
    {
        public HttpClient Client { get; } = client;
        public IServiceProvider Services { get; } = services;

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "MyGPASS.Api.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    private sealed class FakeAuthService : IAuthService
    {
        public Task<UserResponseDto> RegisterAsync(UserRegisterRequestDto request)
            => Task.FromResult(new UserResponseDto { UserId = 1, MobileNumber = request.MobileNumber, Email = request.Email, FirstName = request.FirstName, LastName = request.LastName, IsActive = true, Role = "User" });
        public Task<AuthResponseDto?> LoginAsync(UserLoginRequestDto request) => Task.FromResult<AuthResponseDto?>(new AuthResponseDto
        {
            AccessToken = "test-token",
            ExpiresAt = DateTime.UtcNow.AddMinutes(30),
            User = new UserResponseDto { UserId = 1, MobileNumber = request.MobileNumber, IsActive = true, Role = "User" }
        });
        public Task<bool> VerifyEmailAsync(string token) => Task.FromResult(false);
        public Task ForgotPasswordAsync(string email) => Task.CompletedTask;
        public Task<bool> ResetPasswordAsync(string token, string newPassword) => Task.FromResult(false);
        public Task<User?> GetUserByMobileNumberAsync(string mobileNumber) => Task.FromResult<User?>(null);
    }

    private sealed class FakeBookingService : IBookingService
    {
        public Task<IReadOnlyList<BookingResponseDto>> GetBookingsForUserAsync(long userId)
            => Task.FromResult<IReadOnlyList<BookingResponseDto>>(Array.Empty<BookingResponseDto>());
        public Task<BookingResponseDto> CreateBookingAsync(long userId, BookingCreateRequestDto request)
            => Task.FromResult(new BookingResponseDto { BookingId = 1, UserId = userId, BookingReference = "B-1", Status = "Pending" });
        public Task<BookingResponseDto> CreateGuestBookingAsync(BookingCreateRequestDto request)
            => Task.FromResult(new BookingResponseDto { BookingId = 2, BookingReference = "B-GUEST", Status = "Pending", GuestAccessToken = "guest-token" });
    }

    private sealed class FakePaymentService : IPaymentService
    {
        public Task<PaymentResponseDto> CreatePaymentAsync(long bookingId, decimal amount, string merchantTransId)
            => Task.FromResult(new PaymentResponseDto { PaymentId = 1, BookingId = bookingId, Amount = amount, MerchantTransId = merchantTransId, PaymentStatus = "INIT" });
        public Task<PaymentResponseDto> ConfirmPaymentAsync(long paymentId, long? actorUserId = null)
            => Task.FromResult(new PaymentResponseDto { PaymentId = paymentId, PaymentStatus = "PAID" });
        public Task<PaymentResponseDto> ConfirmPaymentForUserAsync(long userId, long paymentId)
            => Task.FromResult(new PaymentResponseDto { PaymentId = paymentId, PaymentStatus = "PAID" });
        public Task<PaymentResponseDto> ConfirmPaymentForGuestAsync(long paymentId, string guestAccessToken)
            => throw new ArgumentException("Guest payment was not found.");
    }

    private sealed class FakeQRCodeService : IQRCodeService
    {
        public Task<IReadOnlyList<QRCodeResponseDto>> GetQRCodesForUserAsync(long userId, long bookingId)
            => Task.FromResult<IReadOnlyList<QRCodeResponseDto>>(Array.Empty<QRCodeResponseDto>());
        public Task<IReadOnlyList<QRCodeResponseDto>> GetQRCodesForGuestAsync(long bookingId, string guestAccessToken)
            => throw new ArgumentException("Guest QR code was not found.");
        public Task<IReadOnlyList<QRCodeResponseDto>> EnsureQRCodesAsync(long bookingId)
            => Task.FromResult<IReadOnlyList<QRCodeResponseDto>>(Array.Empty<QRCodeResponseDto>());
    }

    private sealed class FakePortService : IPortService
    {
        public Task<IReadOnlyList<PortResponseDto>> GetPortsAsync()
            => Task.FromResult<IReadOnlyList<PortResponseDto>>(Array.Empty<PortResponseDto>());
    }

    private sealed class FakeShippingLineService : IShippingLineService
    {
        public Task<IReadOnlyList<ShippingLineResponseDto>> GetShippingLinesAsync()
            => Task.FromResult<IReadOnlyList<ShippingLineResponseDto>>(Array.Empty<ShippingLineResponseDto>());
    }

    private sealed class FakeVesselService : IVesselService
    {
        public Task<IReadOnlyList<VesselResponseDto>> GetVesselsAsync()
            => Task.FromResult<IReadOnlyList<VesselResponseDto>>(Array.Empty<VesselResponseDto>());
    }

    private sealed class FakeVesselVisitService : IVesselVisitService
    {
        public Task<IReadOnlyList<VesselVisitResponseDto>> GetVesselVisitsAsync()
            => Task.FromResult<IReadOnlyList<VesselVisitResponseDto>>(Array.Empty<VesselVisitResponseDto>());
    }
}
