using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using MyGPASS.Api.Controllers;
using MyGPASS.Api.Security;
using Xunit;

namespace MyGPASS.Api.Tests;

public class PublicSurfaceTests
{
    [Fact]
    public void AdminEndpoints_AreAbsent()
    {
        var apiAssembly = typeof(BookingsController).Assembly;

        Assert.Null(apiAssembly.GetType("MyGPASS.Api.Controllers.ScanLogsController"));
        Assert.Null(apiAssembly.GetType("MyGPASS.Api.Services.ScanLogService"));
        Assert.Null(typeof(BookingsController).GetMethod("GetBookings"));
        Assert.Null(typeof(PaymentsController).GetMethod("GetPayments"));
        Assert.Null(typeof(PaymentsController).GetMethod("ConfirmPayment"));
        Assert.Null(typeof(QRCodesController).GetMethod("GetQRCodes"));

        Assert.NotNull(typeof(BookingsController).GetMethod(nameof(BookingsController.GetMyBookings)));
        Assert.NotNull(typeof(BookingsController).GetMethod(nameof(BookingsController.CreateBooking)));
        Assert.NotNull(typeof(BookingsController).GetMethod(nameof(BookingsController.CreateGuestBooking)));
        Assert.NotNull(typeof(PaymentsController).GetMethod(nameof(PaymentsController.DemoConfirmPayment)));
        Assert.NotNull(typeof(PaymentsController).GetMethod(nameof(PaymentsController.DemoConfirmGuestPayment)));
        Assert.NotNull(typeof(QRCodesController).GetMethod(nameof(QRCodesController.GetMyQRCodes)));
        Assert.NotNull(typeof(QRCodesController).GetMethod(nameof(QRCodesController.GetGuestQRCodes)));

        foreach (var controller in new[]
        {
            typeof(BookingsController),
            typeof(PaymentsController),
            typeof(QRCodesController)
        })
        {
            Assert.DoesNotContain(controller.GetMethods(), HasAdminRole);
            Assert.DoesNotContain(controller.GetMethods(), IsUnscopedGet);
        }
    }

    private static bool HasAdminRole(MethodInfo method)
        => method.GetCustomAttributes(typeof(AuthorizeAttribute), true)
            .Cast<AuthorizeAttribute>()
            .Any(attribute => attribute.Roles?.Split(',').Select(role => role.Trim()).Contains(Roles.Admin) == true);

    private static bool IsUnscopedGet(MethodInfo method)
    {
        var get = method.GetCustomAttributes(typeof(HttpGetAttribute), true)
            .Cast<HttpGetAttribute>()
            .SingleOrDefault();
        return get is not null && string.IsNullOrEmpty(get.Template);
    }
}
