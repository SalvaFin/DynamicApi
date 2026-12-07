using System.Reflection;
using Dynamic.Fidelity.Application.Common;
using Dynamic.Fidelity.Application.Contracts.Services;
using Dynamic.Fidelity.Application.Models;
using Dynamic.Fidelity.Application.Services;
using Dynamic.Fidelity.Domain.Entities;
using Dynamic.Fidelity.Domain.Enums;
using Dynamic.Fidelity.Infrastructure.Persistence;
using Dynamic.Fidelity.Infrastructure.Repositories;
using Dynamic.Negocios.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Dynamic.Fidelity.Tests;

public class TicketPurchaseLimitTests
{
    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    [InlineData(null, 1)]
    public async Task PurchaseCapCountsPurchasesAndEachCopyKeepsItsOwnUses(int? purchaseCap, int uses)
    {
        await using var db = new DynamicFidelityDbContext(new DbContextOptionsBuilder<DynamicFidelityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        await using var businesses = new DynamicNegociosDbContext(new DbContextOptionsBuilder<DynamicNegociosDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        Guid user = Guid.NewGuid(), business = Guid.NewGuid();
        var template = new Ticket { Id = Guid.NewGuid(), NegocioId = business, Nombre = "Descuento",
            EsPlantilla = true, Publicado = true, PuntosCoste = 10, MaxUsosPorCliente = uses,
            EsDeUnSoloUso = uses == 1, MaxComprasPorCliente = purchaseCap, ExpiresAtUtc = DateTime.UtcNow.AddDays(7) };
        db.Tickets.Add(template);
        db.Points.Add(new Points { Id = Guid.NewGuid(), UserId = user, NegocioId = business });
        // A copy received through another channel must not consume the purchase allowance.
        db.Tickets.Add(TicketService.BuildAssignedTicket(template, user, DateTime.UtcNow));
        await db.SaveChangesAsync();
        var points = DispatchProxy.Create<IPointsService, Stub>();
        ((Stub)(object)points).Handler = (_, args) => {
            db.PointsTransactions.Add(new PointsTransaction {
                Id = Guid.NewGuid(), UserId = user, NegocioId = business,
                TransactionType = PointsTransactionType.Spend, Reference = (string?)args![4] });
            return Task.FromResult(ServiceResult<PointsSummary>.Success(new PointsSummary()));
        };
        var events = DispatchProxy.Create<ITicketEventPublisher, Stub>();
        ((Stub)(object)events).Handler = (_, _) => Task.CompletedTask;
        var service = new TicketService(db, businesses, new TicketRepository(db), new PointsRepository(db),
            null!, null!, points, events);

        int allowed = purchaseCap ?? 3;
        for (int i = 0; i < allowed; i++)
        {
            var result = await service.UnlockAsync(business, template.Id, user);
            Assert.True(result.Succeeded, result.ErrorMessage);
            Assert.Equal(0, result.Data!.UsosConsumidos);
            Assert.Equal(uses, result.Data.MaxUsosPorCliente);
        }
        if (purchaseCap.HasValue)
        {
            var rejected = await service.UnlockAsync(business, template.Id, user);
            Assert.False(rejected.Succeeded);
            Assert.Equal(allowed, await db.PointsTransactions.CountAsync());
        }
        Assert.Equal(allowed + 1, await db.Tickets.CountAsync(t => t.ParentTicketId == template.Id));
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo?, object?[]?, object?> Handler { get; set; } = null!;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod, args);
    }
}
