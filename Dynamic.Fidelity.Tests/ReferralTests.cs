using Dynamic.Fidelity.Application.Contracts.Services;
using Dynamic.Fidelity.Application.DTOs.Requests;
using Dynamic.Fidelity.Application.Options;
using Dynamic.Fidelity.Application.Services;
using Dynamic.Fidelity.Domain.Entities;
using Dynamic.Fidelity.Domain.Enums;
using Dynamic.Fidelity.Infrastructure.Persistence;
using Dynamic.Fidelity.Infrastructure.Repositories;
using Dynamic.Negocios.Domain.Entities;
using Dynamic.Negocios.Infrastructure.Persistence;
using Dynamic.Negocios.Infrastructure.Repositories;
using Dynamic.Notify.Application.Contracts;
using Dynamic.Notify.Application.Models;
using Dynamic.Notify.Application.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace Dynamic.Fidelity.Tests;

public class ReferralTests
{
    [MariaDbFact]
    public async Task MariaDbSerializesDuplicateInvitesClaimsAndRedemptions()
    {
        await using var f = await Fixture.Create(mariaDb: true);
        async Task<T> InScope<T>(Func<DynamicFidelityDbContext, DynamicNegociosDbContext, ReferralService, Task<T>> action)
        {
            await using var db = new DynamicFidelityDbContext(new DbContextOptionsBuilder<DynamicFidelityDbContext>()
                .UseMySql(f.Db.Database.GetConnectionString(), new MariaDbServerVersion(new Version(11, 4, 5))).Options);
            await using var businesses = new DynamicNegociosDbContext(new DbContextOptionsBuilder<DynamicNegociosDbContext>()
                .UseMySql(f.BusinessDb.Database.GetConnectionString(), new MariaDbServerVersion(new Version(11, 4, 5))).Options);
            var referrals = new ReferralService(db, businesses, f.Directory, f.Events, f.Email,
                Options.Create(new FidelityQrOptions { PublicBaseUrl = "https://dynamic.example" }), Options.Create(f.Smtp));
            return await action(db, businesses, referrals);
        }
        var invitations = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => InScope((db, businesses, referrals) =>
            referrals.InviteAsync(f.Business.Id, f.Sender.Id, "friend@example.com", default))));
        Assert.Single(invitations.Where(x => x.Succeeded));
        Assert.Equal(1, await f.Db.ReferralInvitations.CountAsync());
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => InScope(async (db, businesses, referrals) =>
        {
            await referrals.ClaimPendingAsync(f.Friend.Id, default); return true;
        })));
        var gift = await f.Db.Tickets.AsNoTracking().SingleAsync(x => x.UserId == f.Friend.Id);
        var redemptions = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => InScope((db, businesses, referrals) =>
        {
            var qr = new TicketQrService(db, new TicketRepository(db), null!, null!, new NegocioRepository(businesses), null!,
                new NegocioAudienciaService(businesses, db, null!), f.Events, Options.Create(new FidelityQrOptions()), referrals);
            return qr.ValidateAssignedTicketQrAsync(f.Business.Id, Guid.NewGuid(), true, new ValidateTicketQrRequest
            { TicketCode = gift.CodigoVisible, PurchaseAmount = 30 });
        })));
        Assert.Single(redemptions.Where(x => x.Succeeded));
        Assert.Equal(1, await f.Db.TicketRedemptions.CountAsync());
        Assert.Equal(1, await f.Db.Tickets.CountAsync(x => x.UserId == f.Sender.Id));
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => InScope(async (db, businesses, referrals) =>
        { await referrals.SendNextEmailAsync(default); return true; })));
        Assert.Single(f.Email.Messages);
        f.Db.Tickets.Add(new Ticket { Id = Guid.NewGuid(), NegocioId = f.Business.Id, EsPlantilla = true, Activo = true,
            CategoriaEnvioEspecial = CategoriaEnvioTicket.InvitacionClienteNuevo, Nombre = "Duplicado", ExpiresAtUtc = DateTime.UtcNow.AddDays(1) });
        await Assert.ThrowsAsync<DbUpdateException>(() => f.Db.SaveChangesAsync());
    }

    [Fact]
    public async Task InvitedFriendReceivesSnapshotAndInviterOnlyReceivesOneRewardAfterSuccessfulRedemption()
    {
        await using var f = await Fixture.Create();
        f.Template.EsDeUnSoloUso = false;
        f.Template.MaxUsosPorCliente = 3;
        f.Template.GastoMinimoRequerido = 20;
        await f.Db.SaveChangesAsync();
        var result = await f.Invite();
        Assert.True(result.Succeeded, result.ErrorMessage);
        var invitation = await f.Db.ReferralInvitations.SingleAsync();
        Guid giftId = invitation.RecipientTicketId;
        Assert.Null(invitation.RewardTicketId);
        Assert.Null((await f.Db.Tickets.FindAsync(giftId))!.UserId);
        f.Template.Valor = 80;
        f.Template.Descripcion = "Condiciones nuevas";
        f.Template.Activo = false;
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();

        await f.Referrals.ClaimPendingAsync(f.Friend.Id, default);
        f.Db.ChangeTracker.Clear();
        await f.Referrals.ClaimPendingAsync(f.Friend.Id, default);
        var gift = await f.Db.Tickets.SingleAsync(x => x.Id == giftId);
        Assert.Equal(f.Friend.Id, gift.UserId);
        Assert.Equal(10m, gift.Valor);
        Assert.Equal("Regalo original", gift.Descripcion);
        var audience = await f.BusinessDb.NegociosAudiencias.SingleAsync(x => x.UserId == f.Friend.Id);
        Assert.False(audience.PermiteCorreosPromocionales);
        Assert.Null(audience.CorreosPromocionalesAceptadosAtUtc);
        Assert.Empty(await f.Db.Tickets.Where(x => x.UserId == f.Sender.Id).ToListAsync());

        var failed = await f.Redeem(gift.CodigoVisible!, 10);
        Assert.False(failed.Succeeded);
        Assert.Empty(await f.Db.TicketRedemptions.ToListAsync());
        Assert.Null((await f.Db.ReferralInvitations.SingleAsync()).RewardTicketId);

        var successful = await f.Redeem(gift.CodigoVisible!, 30);
        Assert.True(successful.Succeeded, successful.ErrorMessage);
        var reward = await f.Db.Tickets.SingleAsync(x => x.UserId == f.Sender.Id);
        Assert.Equal(gift.Valor, reward.Valor);
        Assert.Equal(gift.Descripcion, reward.Descripcion);
        Assert.Equal(gift.GastoMinimoRequerido, reward.GastoMinimoRequerido);
        Assert.Equal(gift.ParentTicketId, reward.ParentTicketId);
        Assert.NotEqual(gift.CodigoVisible, reward.CodigoVisible);
        Assert.True(reward.ExpiresAtUtc > DateTime.UtcNow.AddDays(29));
        Assert.True((await f.Db.ReferralInvitations.SingleAsync()).RewardedAtUtc.HasValue);

        Assert.True((await f.Redeem(gift.CodigoVisible!, 30)).Succeeded);
        Assert.Single(await f.Db.Tickets.Where(x => x.UserId == f.Sender.Id).ToListAsync());
        Assert.True((await f.Redeem(reward.CodigoVisible!, 30)).Succeeded);
        Assert.Equal(3, await f.Db.Tickets.CountAsync()); // template + friend's gift + one reward
    }

    [Fact]
    public async Task GiftCannotBeClaimedByAnotherEmailOrUnconfirmedAccount()
    {
        await using var f = await Fixture.Create();
        Assert.True((await f.Invite()).Succeeded);
        f.Db.ChangeTracker.Clear();
        await f.Referrals.ClaimPendingAsync(f.Sender.Id, default);
        f.Directory.Items[f.Friend.Id] = f.Friend with { EmailConfirmed = false };
        await f.Referrals.ClaimPendingAsync(f.Friend.Id, default);
        Assert.Null((await f.Db.ReferralInvitations.SingleAsync()).ClaimedAtUtc);
        Assert.Null((await f.Db.Tickets.SingleAsync(x => !x.EsPlantilla)).UserId);
    }

    [Fact]
    public async Task SendingRequiresMembershipAndRejectsSelfInvalidEmailAndExistingClients()
    {
        await using var f = await Fixture.Create();
        Assert.False((await f.Referrals.GetOfferAsync(f.Business.Id, f.Friend.Id, default)).Succeeded);
        Assert.False((await f.Referrals.InviteAsync(f.Business.Id, f.Friend.Id, "new@example.com", default)).Succeeded);
        Assert.False((await f.Invite("  SENDER@EXAMPLE.COM ")).Succeeded);
        Assert.False((await f.Invite("wrong-email")).Succeeded);
        f.BusinessDb.NegociosAudiencias.Add(new NegocioAudiencia { Id = Guid.NewGuid(), NegocioId = f.Business.Id, UserId = f.Friend.Id, Activa = false });
        await f.BusinessDb.SaveChangesAsync();
        Assert.False((await f.Invite()).Succeeded);
        Assert.Empty(await f.Db.ReferralInvitations.ToListAsync());
    }

    [Fact]
    public async Task DuplicateEmailIsCaseInsensitiveAndDailyLimitApplies()
    {
        await using var f = await Fixture.Create();
        Assert.True((await f.Invite()).Succeeded);
        Assert.False((await f.Invite(" FRIEND@example.com ")).Succeeded);
        for (int i = 0; i < 9; i++) Assert.True((await f.Invite($"friend{i}@example.com")).Succeeded);
        Assert.False((await f.Invite("eleventh@example.com")).Succeeded);
        Assert.Equal(10, await f.Db.ReferralInvitations.CountAsync());
    }

    [Fact]
    public async Task ExpiredOrUnpublishedTemplateDoesNotOfferInvitations()
    {
        await using var f = await Fixture.Create();
        f.Template.Publicado = false;
        await f.Db.SaveChangesAsync();
        Assert.Null((await f.Referrals.GetOfferAsync(f.Business.Id, f.Sender.Id, default)).Data);
        Assert.False((await f.Invite()).Succeeded);
        f.Template.Publicado = true;
        f.Template.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
        await f.Db.SaveChangesAsync();
        Assert.False((await f.Invite()).Succeeded);
    }

    [Fact]
    public async Task EmailQueueRetriesAndNeverMarksFailedDeliveryAsSent()
    {
        await using var f = await Fixture.Create();
        Assert.True((await f.Invite()).Succeeded);
        f.Email.Fail = true;
        await f.Referrals.SendNextEmailAsync(default);
        var invitation = await f.Db.ReferralInvitations.SingleAsync();
        Assert.Null(invitation.EmailSentAtUtc);
        Assert.Equal(1, invitation.EmailAttempts);
        Assert.True(invitation.NextEmailAttemptAtUtc > DateTime.UtcNow);
        invitation.NextEmailAttemptAtUtc = DateTime.UtcNow.AddSeconds(-1);
        await f.Db.SaveChangesAsync();
        f.Email.Fail = false;
        await f.Referrals.SendNextEmailAsync(default);
        Assert.NotNull(invitation.EmailSentAtUtc);
        Assert.Contains("10%", f.Email.Messages.Single().TextBody);
        Assert.Contains("/portal/tickets", f.Email.Messages.Single().HtmlBody);
        Assert.Contains("friend@example.com", f.Email.Messages.Single().ToEmail);
        await f.Referrals.SendNextEmailAsync(default);
        Assert.Single(f.Email.Messages);
    }

    [Fact]
    public async Task DisabledSmtpKeepsInvitationPending()
    {
        await using var f = await Fixture.Create();
        Assert.True((await f.Invite()).Succeeded);
        f.Smtp.Enabled = false;
        await f.Referrals.SendNextEmailAsync(default);
        Assert.Null((await f.Db.ReferralInvitations.SingleAsync()).EmailSentAtUtc);
        Assert.Empty(f.Email.Messages);
    }

    [Fact]
    public async Task OnlyOneActiveReferralTemplateCanBeCreatedOrActivatedAndConfigurationFollowsEdits()
    {
        await using var f = await Fixture.Create();
        var service = new TicketService(f.Db, f.BusinessDb, new TicketRepository(f.Db), null!, new NegocioRepository(f.BusinessDb), null!, null!, f.Events);
        var duplicate = await service.CreateAsync(f.Business.Id, f.Sender.Id, true, new CreateTicketRequest
        { Nombre = "Otra invitación", CategoriaEnvioEspecial = CategoriaEnvioTicket.InvitacionClienteNuevo });
        Assert.False(duplicate.Succeeded);
        var other = await service.CreateAsync(f.Business.Id, f.Sender.Id, true, new CreateTicketRequest { Nombre = "Otro ticket" });
        Assert.True(other.Succeeded);
        var converted = await service.UpdateAsync(f.Business.Id, other.Data!.Id, f.Sender.Id, true, new UpdateTicketRequest
        { Nombre = "Convertido", CategoriaEnvioEspecial = CategoriaEnvioTicket.InvitacionClienteNuevo });
        Assert.False(converted.Succeeded);
        Assert.True((await service.UpdateAsync(f.Business.Id, f.Template.Id, f.Sender.Id, true, new UpdateTicketRequest
        { Nombre = "Mi invitación", CategoriaEnvioEspecial = CategoriaEnvioTicket.InvitacionClienteNuevo })).Succeeded);
        Assert.Equal(f.Template.Id, f.Business.BonoInvitacionNuevoClienteTicketId);
        Assert.True(f.Business.PermiteProgramaReferidos);
        Assert.True((await service.DeleteAsync(f.Business.Id, f.Template.Id, f.Sender.Id, true)).Succeeded);
        Assert.Null(f.Business.BonoInvitacionNuevoClienteTicketId);
        Assert.False(f.Business.PermiteProgramaReferidos);
    }

    private sealed class Directory : IReferralUserDirectory
    {
        public Dictionary<Guid, ReferralUser> Items { get; } = [];
        public Task<ReferralUser?> GetByIdAsync(Guid id, CancellationToken ct) => Task.FromResult(Items.GetValueOrDefault(id));
        public Task<ReferralUser?> GetByEmailAsync(string email, CancellationToken ct) => Task.FromResult(Items.Values.FirstOrDefault(x => x.Email?.ToUpperInvariant() == email));
    }
    private sealed class EmailRecorder : IEmailNotificationService
    {
        public bool Fail { get; set; }
        public List<EmailMessage> Messages { get; } = [];
        public Task SendAsync(EmailMessage message, CancellationToken ct) { if (Fail) throw new IOException("SMTP test failure"); Messages.Add(message); return Task.CompletedTask; }
    }
    private sealed class EventRecorder : ITicketEventPublisher
    {
        public Task PublishReceivedAsync(Ticket ticket, string source, CancellationToken ct) => Task.CompletedTask;
        public Task PublishRejectedAsync(Ticket ticket, string message, CancellationToken ct) => Task.CompletedTask;
        public Task PublishUsedAsync(Ticket ticket, Guid user, DateTime at, CancellationToken ct) => Task.CompletedTask;
    }
    private sealed class Fixture : IAsyncDisposable
    {
        public DynamicFidelityDbContext Db { get; }
        public DynamicNegociosDbContext BusinessDb { get; }
        private readonly bool _mariaDb;
        private Fixture(bool mariaDb)
        {
            _mariaDb = mariaDb;
            var fidelity = new DbContextOptionsBuilder<DynamicFidelityDbContext>();
            var businesses = new DbContextOptionsBuilder<DynamicNegociosDbContext>();
            if (mariaDb)
            {
                string connection = Environment.GetEnvironmentVariable("DYNAMIC_REFERRAL_TEST_CONNECTION")!;
                var fidelityConnection = new MySqlConnector.MySqlConnectionStringBuilder(connection) { Database = "dynamic_referral_it_f_" + Guid.NewGuid().ToString("N") };
                var businessConnection = new MySqlConnector.MySqlConnectionStringBuilder(connection) { Database = "dynamic_referral_it_b_" + Guid.NewGuid().ToString("N") };
                fidelity.UseMySql(fidelityConnection.ConnectionString, new MariaDbServerVersion(new Version(11, 4, 5)));
                businesses.UseMySql(businessConnection.ConnectionString, new MariaDbServerVersion(new Version(11, 4, 5)));
            }
            else { fidelity.UseInMemoryDatabase(Guid.NewGuid().ToString()); businesses.UseInMemoryDatabase(Guid.NewGuid().ToString()); }
            Db = new(fidelity.Options); BusinessDb = new(businesses.Options);
        }
        public Negocio Business { get; } = new() { Id = Guid.NewGuid(), NombreComercial = "Café", Activo = true, PublicadoPortal = true, ZonaHoraria = "Europe/Madrid" };
        public ReferralUser Sender { get; } = new(Guid.NewGuid(), "sender@example.com", "Ana", null, true, true, true);
        public ReferralUser Friend { get; } = new(Guid.NewGuid(), "friend@example.com", "Luis", null, true, true, true);
        public Directory Directory { get; } = new();
        public EmailRecorder Email { get; } = new();
        public EventRecorder Events { get; } = new();
        public SmtpOptions Smtp { get; } = new() { Enabled = true };
        public Ticket Template { get; private set; } = null!;
        public ReferralService Referrals { get; private set; } = null!;
        public static async Task<Fixture> Create(bool mariaDb = false)
        {
            var f = new Fixture(mariaDb);
            if (mariaDb) { await f.Db.Database.EnsureCreatedAsync(); await f.BusinessDb.Database.EnsureCreatedAsync(); }
            f.Directory.Items.Add(f.Sender.Id, f.Sender); f.Directory.Items.Add(f.Friend.Id, f.Friend);
            f.BusinessDb.Negocios.Add(f.Business);
            f.BusinessDb.NegociosAudiencias.Add(new NegocioAudiencia { Id = Guid.NewGuid(), NegocioId = f.Business.Id, UserId = f.Sender.Id });
            f.Template = new Ticket { Id = Guid.NewGuid(), NegocioId = f.Business.Id, Nombre = "10% para los dos", Descripcion = "Regalo original",
                Tipo = TipoTicket.Porcentual, Valor = 10, DescuentoPorcentaje = 10, CategoriaEnvioEspecial = CategoriaEnvioTicket.InvitacionClienteNuevo,
                EsPlantilla = true, Activo = true, Publicado = true, ExpiresAtUtc = DateTime.UtcNow.AddDays(60), ValidezDiasDesdeAsignacion = 30 };
            f.Db.Tickets.Add(f.Template);
            await f.Db.SaveChangesAsync(); await f.BusinessDb.SaveChangesAsync();
            f.Referrals = new(f.Db, f.BusinessDb, f.Directory, f.Events, f.Email,
                Options.Create(new FidelityQrOptions { PublicBaseUrl = "https://dynamic.example" }), Options.Create(f.Smtp));
            return f;
        }
        public Task<Dynamic.Fidelity.Application.Common.ServiceResult<Guid>> Invite(string email = "friend@example.com") => Referrals.InviteAsync(Business.Id, Sender.Id, email, default);
        public Task<Dynamic.Fidelity.Application.Common.ServiceResult<Dynamic.Fidelity.Application.DTOs.Responses.ValidateTicketQrResponse>> Redeem(string code, decimal amount)
        {
            var qr = new TicketQrService(Db, new TicketRepository(Db), null!, null!, new NegocioRepository(BusinessDb), null!,
                new NegocioAudienciaService(BusinessDb, Db, null!), Events, Options.Create(new FidelityQrOptions()), Referrals);
            return qr.ValidateAssignedTicketQrAsync(Business.Id, Guid.NewGuid(), true, new ValidateTicketQrRequest { TicketCode = code, PurchaseAmount = amount });
        }
        public async ValueTask DisposeAsync()
        {
            if (_mariaDb)
            {
                await Db.Database.EnsureDeletedAsync();
                await BusinessDb.Database.EnsureDeletedAsync();
            }
            await Db.DisposeAsync(); await BusinessDb.DisposeAsync();
        }
    }
}

public sealed class MariaDbFactAttribute : FactAttribute
{
    public MariaDbFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DYNAMIC_REFERRAL_TEST_CONNECTION")))
            Skip = "Define DYNAMIC_REFERRAL_TEST_CONNECTION against an isolated MariaDB server to test concurrency.";
    }
}
