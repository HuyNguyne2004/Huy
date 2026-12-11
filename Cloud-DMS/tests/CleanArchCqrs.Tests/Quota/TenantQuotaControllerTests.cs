using System.Text.Json;
using CleanArchCqrs.API.Controllers.Admin;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.GrantTenantStorageQuota;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.ReduceTenantStorageQuota;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using CleanArchCqrs.Application.Features.SystemAdmin.Queries.GetTenantStorageQuota;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace CleanArchCqrs.Tests.Quota;

public class TenantQuotaControllerTests
{
    [Theory]
    [InlineData("{}", false)]
    [InlineData("{\"quotaBytes\":null}", false)]
    [InlineData("{\"quotaBytes\":-1}", false)]
    [InlineData("{\"quotaBytes\":0}", true)]
    [InlineData("{\"quotaBytes\":9223372036854775807}", true)]
    public void RequestValidation_RequiresExplicitNonnegativeQuota(string json, bool expected)
    {
        var request = JsonSerializer.Deserialize<AllocateTenantQuotaRequest>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var collection = new ServiceCollection().AddLogging();
        collection.AddControllers();
        using var services = collection.BuildServiceProvider();
        var context = new ActionContext(new DefaultHttpContext { RequestServices = services },
            new RouteData(), new ActionDescriptor());
        // Exercise MVC's record-constructor metadata, as used by [ApiController].
        services.GetRequiredService<IObjectModelValidator>().Validate(context, null, string.Empty, request);
        context.ModelState.IsValid.Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-1L)]
    public async Task InvalidQuota_DoesNotInvokeApplicationServices(long? bytes)
    {
        var sender = new Mock<ISender>(MockBehavior.Strict);
        using var services = new ServiceCollection().AddSingleton(sender.Object).BuildServiceProvider();
        var controller = Controller(services);
        var result = await controller.AllocateTenantQuota(Guid.NewGuid(), new(Guid.NewGuid(), bytes));
        result.Result.Should().BeOfType<BadRequestObjectResult>();
        sender.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(3L)]
    public async Task ReductionBelowUsedAndAllocated_RoutesThroughExistingReductionCommand(long target)
    {
        var tenantId = Guid.NewGuid();
        var sender = new Mock<ISender>(MockBehavior.Strict);
        sender.Setup(s => s.Send(It.Is<GetTenantStorageQuotaQuery>(q => q.TenantId == tenantId), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TenantStorageQuotaDto { TenantId = tenantId, StorageQuotaBytes = 10, StorageUsedBytes = 8, AllocatedToDepartmentsBytes = 9 });
        sender.Setup(s => s.Send(It.Is<ReduceTenantStorageQuotaCommand>(q => q.TenantId == tenantId && q.Bytes == 10 - target), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TenantStorageQuotaDto { TenantId = tenantId, StorageQuotaBytes = target });
        using var services = new ServiceCollection().AddSingleton(sender.Object).BuildServiceProvider();
        var result = await Controller(services).AllocateTenantQuota(tenantId, new(Guid.Empty, target));
        result.Result.Should().BeOfType<OkObjectResult>();
        sender.VerifyAll();
    }

    [Fact]
    public async Task Increase_GrantsOnlyDeltaOnSelectedProvider()
    {
        var tenantId = Guid.NewGuid(); var providerId = Guid.NewGuid();
        var sender = new Mock<ISender>(MockBehavior.Strict);
        sender.Setup(s => s.Send(It.IsAny<GetTenantStorageQuotaQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TenantStorageQuotaDto { TenantId = tenantId, StorageQuotaBytes = 10 });
        sender.Setup(s => s.Send(It.Is<GrantTenantStorageQuotaCommand>(q => q.TenantId == tenantId && q.StorageProviderId == providerId && q.Bytes == 2), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TenantStorageQuotaDto { TenantId = tenantId, StorageQuotaBytes = 12 });
        using var services = new ServiceCollection().AddSingleton(sender.Object).BuildServiceProvider();
        var result = await Controller(services).AllocateTenantQuota(tenantId, new(providerId, 12));
        result.Result.Should().BeOfType<OkObjectResult>();
        sender.VerifyAll();
    }

    private static TenantQuotaController Controller(IServiceProvider services) => new()
    {
        ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
    };
}
