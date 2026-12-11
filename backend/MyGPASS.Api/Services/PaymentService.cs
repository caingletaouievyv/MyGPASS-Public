using MyGPASS.Api.Data;
using MyGPASS.Api.DTOs.Payments;
using MyGPASS.Api.Services.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace MyGPASS.Api.Services;

public class PaymentService : IPaymentService
{
    private readonly MyGPASSDbContext _dbContext;
    private readonly IQRCodeService _qrCodeService;
    private readonly ILogger<PaymentService> _logger;

    public PaymentService(MyGPASSDbContext dbContext, IQRCodeService qrCodeService, ILogger<PaymentService> logger)
    {
        _dbContext = dbContext;
        _qrCodeService = qrCodeService;
        _logger = logger;
    }

    public async Task<IReadOnlyList<PaymentResponseDto>> GetPaymentsAsync()
    {
        return await _dbContext.Payments
            .AsNoTracking()
            .Select(payment => new PaymentResponseDto
            {
                PaymentId = payment.PaymentId,
                BookingId = payment.BookingId,
                MerchantTransId = payment.MerchantTransId,
                AcquirementId = payment.AcquirementId,
                TransactionId = payment.TransactionId,
                Amount = payment.Amount,
                Currency = payment.Currency,
                PaymentStatus = payment.PaymentStatus,
                CheckoutUrl = payment.CheckoutUrl,
                PaidAt = payment.PaidAt,
                CreatedAt = payment.CreatedAt,
                UpdatedAt = payment.UpdatedAt
            })
            .ToListAsync();
    }

    public async Task<PaymentResponseDto> CreatePaymentAsync(long bookingId, decimal amount, string merchantTransId)
    {
        var now = DateTime.UtcNow;

        var payment = new MyGPASS.Api.Models.Payment
        {
            BookingId = bookingId,
            MerchantTransId = merchantTransId,
            Amount = amount,
            Currency = "PHP",
            PaymentStatus = "INIT",
            AcquirementId = null,
            TransactionId = null,
            CheckoutUrl = null,
            PaidAt = null,
            CreatedAt = now,
            UpdatedAt = now
        };

        _dbContext.Payments.Add(payment);
        await _dbContext.SaveChangesAsync();

        return MapPayment(payment);
    }

    public async Task<PaymentResponseDto> ConfirmPaymentAsync(long paymentId, long? actorUserId = null)
    {
        var payment = await LoadPaymentAsync(paymentId);
        if (payment == null)
        {
            _logger.LogWarning(
                "Action={Action} Outcome={Outcome} ReasonCode={ReasonCode} ActorUserId={ActorUserId} PaymentId={PaymentId} BookingId={BookingId} Utc={UtcNow}",
                "ConfirmPayment", "Failed", "PaymentNotFound", actorUserId, paymentId, null, DateTime.UtcNow);
            throw new ArgumentException("Payment was not found.");
        }

        if (payment.PaymentStatus == "PAID")
        {
            await _qrCodeService.EnsureQRCodesAsync(payment.BookingId);
            _logger.LogInformation(
                "Action={Action} Outcome={Outcome} ReasonCode={ReasonCode} ActorUserId={ActorUserId} PaymentId={PaymentId} BookingId={BookingId} Utc={UtcNow}",
                "ConfirmPayment", "AlreadyPaid", "IdempotentConfirmation", actorUserId, payment.PaymentId, payment.BookingId, DateTime.UtcNow);
            return MapPayment(payment);
        }

        if (payment.PaymentStatus != "INIT" || payment.Booking.Status != "Pending")
        {
            _logger.LogWarning(
                "Action={Action} Outcome={Outcome} ReasonCode={ReasonCode} ActorUserId={ActorUserId} PaymentId={PaymentId} BookingId={BookingId} Utc={UtcNow}",
                "ConfirmPayment", "Failed", "InvalidPaymentState", actorUserId, payment.PaymentId, payment.BookingId, DateTime.UtcNow);
            throw new InvalidOperationException("Payment is not in a confirmable state.");
        }

        var now = DateTime.UtcNow;
        payment.PaymentStatus = "PAID";
        payment.PaidAt = now;
        payment.UpdatedAt = now;
        payment.Booking.Status = "Confirmed";
        payment.Booking.UpdatedAt = now;

        IDbContextTransaction? transaction = null;
        try
        {
            if (_dbContext.Database.IsRelational())
            {
                transaction = await _dbContext.Database.BeginTransactionAsync();
            }

            await _dbContext.SaveChangesAsync();
            await _qrCodeService.EnsureQRCodesAsync(payment.BookingId);

            if (transaction != null)
            {
                await transaction.CommitAsync();
            }
        }
        catch (DbUpdateConcurrencyException)
        {
            if (transaction != null)
            {
                await transaction.RollbackAsync();
            }

            _dbContext.ChangeTracker.Clear();
            payment = await LoadPaymentAsync(paymentId);
            if (payment?.PaymentStatus != "PAID")
            {
                _logger.LogWarning(
                    "Action={Action} Outcome={Outcome} ReasonCode={ReasonCode} ActorUserId={ActorUserId} PaymentId={PaymentId} BookingId={BookingId} Utc={UtcNow}",
                    "ConfirmPayment", "Failed", "ConcurrencyConflict", actorUserId, paymentId, null, DateTime.UtcNow);
                throw;
            }

            await _qrCodeService.EnsureQRCodesAsync(payment.BookingId);
            _logger.LogInformation(
                "Action={Action} Outcome={Outcome} ReasonCode={ReasonCode} ActorUserId={ActorUserId} PaymentId={PaymentId} BookingId={BookingId} Utc={UtcNow}",
                "ConfirmPayment", "AlreadyPaid", "ConcurrentConfirmation", actorUserId, payment.PaymentId, payment.BookingId, DateTime.UtcNow);
            return MapPayment(payment);
        }
        finally
        {
            if (transaction != null)
            {
                await transaction.DisposeAsync();
            }
        }

        _logger.LogInformation(
            "Action={Action} Outcome={Outcome} ReasonCode={ReasonCode} ActorUserId={ActorUserId} PaymentId={PaymentId} BookingId={BookingId} Utc={UtcNow}",
            "ConfirmPayment", "Success", "PaymentConfirmed", actorUserId, payment.PaymentId, payment.BookingId, DateTime.UtcNow);

        return MapPayment(payment);
    }

    private Task<MyGPASS.Api.Models.Payment?> LoadPaymentAsync(long paymentId)
        => _dbContext.Payments
            .Include(candidate => candidate.Booking)
            .FirstOrDefaultAsync(candidate => candidate.PaymentId == paymentId);

    public async Task<PaymentResponseDto> ConfirmPaymentForUserAsync(long userId, long paymentId)
    {
        var payment = await _dbContext.Payments
            .Include(candidate => candidate.Booking)
            .FirstOrDefaultAsync(candidate => candidate.PaymentId == paymentId);

        if (payment == null)
        {
            _logger.LogWarning(
                "Action={Action} Outcome={Outcome} ReasonCode={ReasonCode} ActorUserId={ActorUserId} PaymentId={PaymentId} BookingId={BookingId} Utc={UtcNow}",
                "ConfirmPayment", "Failed", "PaymentNotFound", userId, paymentId, null, DateTime.UtcNow);
            throw new ArgumentException("Payment was not found.");
        }

        if (payment.Booking.UserId != userId)
        {
            _logger.LogWarning(
                "Action={Action} Outcome={Outcome} ReasonCode={ReasonCode} ActorUserId={ActorUserId} PaymentId={PaymentId} BookingId={BookingId} Utc={UtcNow}",
                "ConfirmPayment", "Failed", "UnauthorizedAccess", userId, paymentId, payment.BookingId, DateTime.UtcNow);
            throw new UnauthorizedAccessException("Payment does not belong to the current user.");
        }

        return await ConfirmPaymentAsync(paymentId, userId);
    }

    public async Task<PaymentResponseDto> ConfirmPaymentForGuestAsync(long paymentId, string guestAccessToken)
    {
        var payment = await _dbContext.Payments
            .Include(candidate => candidate.Booking)
            .FirstOrDefaultAsync(candidate => candidate.PaymentId == paymentId);

        if (payment?.Booking == null || payment.Booking.UserId != null ||
            !GuestAccessTokenService.Matches(guestAccessToken, payment.Booking.GuestAccessTokenHash) ||
            payment.Booking.GuestAccessTokenRevokedAt != null ||
            (payment.Booking.GuestAccessTokenExpiresAt.HasValue && payment.Booking.GuestAccessTokenExpiresAt <= DateTime.UtcNow))
        {
            _logger.LogWarning(
                "Action={Action} Outcome={Outcome} ReasonCode={ReasonCode} ActorUserId={ActorUserId} PaymentId={PaymentId} BookingId={BookingId} Utc={UtcNow}",
                "ConfirmPayment", "Failed", "GuestAccessDenied", null, paymentId, null, DateTime.UtcNow);
            throw new ArgumentException("Guest payment was not found.");
        }

        return await ConfirmPaymentAsync(paymentId);
    }

    private static PaymentResponseDto MapPayment(MyGPASS.Api.Models.Payment payment)
    {
        return new PaymentResponseDto
        {
            PaymentId = payment.PaymentId,
            BookingId = payment.BookingId,
            MerchantTransId = payment.MerchantTransId,
            AcquirementId = payment.AcquirementId,
            TransactionId = payment.TransactionId,
            Amount = payment.Amount,
            Currency = payment.Currency,
            PaymentStatus = payment.PaymentStatus,
            CheckoutUrl = payment.CheckoutUrl,
            PaidAt = payment.PaidAt,
            CreatedAt = payment.CreatedAt,
            UpdatedAt = payment.UpdatedAt
        };
    }
}