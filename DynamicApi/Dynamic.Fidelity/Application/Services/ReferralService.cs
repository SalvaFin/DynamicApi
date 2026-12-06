using System.Net;
using System.Net.Mail;
using Dynamic.Fidelity.Application.Common;
using Dynamic.Fidelity.Application.Contracts.Services;
using Dynamic.Fidelity.Application.DTOs.Responses;
using Dynamic.Fidelity.Application.Mappings;
using Dynamic.Fidelity.Application.Options;
using Dynamic.Fidelity.Domain.Entities;
using Dynamic.Fidelity.Domain.Enums;
using Dynamic.Fidelity.Infrastructure.Persistence;
using Dynamic.Negocios.Domain.Entities;
using Dynamic.Negocios.Infrastructure.Persistence;
using Dynamic.Notify.Application.Contracts;
using Dynamic.Notify.Application.Models;
using Dynamic.Notify.Application.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Dynamic.Fidelity.Application.Services;

public class ReferralService(
    DynamicFidelityDbContext db,
    DynamicNegociosDbContext businesses,
    IReferralUserDirectory users,
    ITicketEventPublisher events,
    IEmailNotificationService email,
    IOptions<FidelityQrOptions> qrOptions,
    IOptions<SmtpOptions> smtpOptions)
{
    public async Task<ServiceResult<TicketResponse?>> GetOfferAsync(Guid businessId, Guid userId, CancellationToken ct)
    {
        if (!await IsMemberAsync(businessId, userId, ct))
            return ServiceResult<TicketResponse?>.Failure("forbidden", "Debes formar parte de este local para invitar amigos.");
        var template = await GetTemplateAsync(businessId, ct);
        return ServiceResult<TicketResponse?>.Success(template?.ToResponse());
    }

    public async Task<ServiceResult<Guid>> InviteAsync(Guid businessId, Guid userId, string recipientEmail, CancellationToken ct)
    {
        recipientEmail = recipientEmail.Trim();
        if (recipientEmail.Length > 255 || !MailAddress.TryCreate(recipientEmail, out var address) ||
            address.Address != recipientEmail)
            return ServiceResult<Guid>.Failure("validation_error", "Introduce un correo electrónico válido.");
        var sender = await users.GetByIdAsync(userId, ct);
        if (sender is null || !sender.IsActive || !sender.RegistrationCompleted ||
            !await IsMemberAsync(businessId, userId, ct))
            return ServiceResult<Guid>.Failure("forbidden", "Debes formar parte de este local para invitar amigos.");
        string normalized = recipientEmail.ToUpperInvariant();
        if (string.Equals(sender.Email?.Trim(), recipientEmail, StringComparison.OrdinalIgnoreCase))
            return ServiceResult<Guid>.Failure("validation_error", "No puedes invitarte a ti mismo.");
        var template = await GetTemplateAsync(businessId, ct);
        if (template is null)
            return ServiceResult<Guid>.Failure("conflict", "Este local no tiene una invitación disponible.");

        // Serialize sends for this business to enforce limits even across API instances.
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        if (transaction is not null)
        {
            await db.Tickets.FromSqlInterpolated($"SELECT * FROM fidelity_tickets WHERE Id = {template.Id} FOR UPDATE")
                .AsNoTracking().ToListAsync(ct);
            template = await GetTemplateAsync(businessId, ct);
            if (template is null)
                return ServiceResult<Guid>.Failure("conflict", "Este local ya no tiene una invitación disponible.");
        }
        if (await db.ReferralInvitations.AnyAsync(x => x.NegocioId == businessId && x.NormalizedEmail == normalized, ct))
            return ServiceResult<Guid>.Failure("conflict", "Ya existe una invitación para ese correo en este local.");
        DateTime now = DateTime.UtcNow;
        if (await db.ReferralInvitations.CountAsync(x => x.NegocioId == businessId && x.InviterUserId == userId && x.CreatedAtUtc > now.AddDays(-1), ct) >= 10)
            return ServiceResult<Guid>.Failure("conflict", "Has alcanzado el límite de 10 invitaciones al día.");
        var recipient = await users.GetByEmailAsync(normalized, ct);
        if (recipient?.Id == userId)
            return ServiceResult<Guid>.Failure("validation_error", "No puedes invitarte a ti mismo.");
        if (recipient is not null && await HasBusinessHistoryAsync(businessId, recipient.Id, ct))
            return ServiceResult<Guid>.Failure("conflict", "Esta invitación es para personas que todavía no forman parte del local.");
        var business = await businesses.Negocios.AsNoTracking().SingleAsync(x => x.Id == businessId, ct);
        Ticket gift = TicketService.BuildAssignedTicket(template, userId, now);
        gift.UserId = null; // Reserved snapshot, assigned only to the account with this email.
        gift.CodigoVisible = $"INV-{Guid.NewGuid():N}"[..20];
        db.Tickets.Add(gift);
        var invitation = new ReferralInvitation
        {
            Id = Guid.NewGuid(), NegocioId = businessId, InviterUserId = userId,
            RecipientEmail = recipientEmail, NormalizedEmail = normalized, RecipientTicketId = gift.Id,
            InviterName = sender.FirstName ?? sender.DisplayName ?? "Un amigo",
            BusinessName = business.NombreComercial, CreatedAtUtc = now, NextEmailAttemptAtUtc = now
        };
        db.ReferralInvitations.Add(invitation);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            if (transaction is not null) await transaction.RollbackAsync(ct);
            db.Entry(invitation).State = EntityState.Detached;
            db.Entry(gift).State = EntityState.Detached;
            if (await db.ReferralInvitations.AnyAsync(x => x.NegocioId == businessId && x.NormalizedEmail == normalized, ct))
                return ServiceResult<Guid>.Failure("conflict", "Ya existe una invitación para ese correo en este local.");
            throw;
        }
        if (transaction is not null) await transaction.CommitAsync(ct);
        return ServiceResult<Guid>.Success(invitation.Id);
    }

    // Called on the authenticated portal: no public URL can claim a different person's gift.
    public async Task ClaimPendingAsync(Guid userId, CancellationToken ct)
    {
        var user = await users.GetByIdAsync(userId, ct);
        if (user is null || !user.IsActive || !user.RegistrationCompleted || !user.EmailConfirmed ||
            string.IsNullOrWhiteSpace(user.Email)) return;
        string normalized = user.Email.Trim().ToUpperInvariant();
        var ids = await db.ReferralInvitations.AsNoTracking()
            .Where(x => x.NormalizedEmail == normalized && x.RewardedAtUtc == null)
            .Select(x => x.Id).ToArrayAsync(ct);
        foreach (Guid id in ids)
        {
            await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
            var invitation = transaction is not null
                ? await db.ReferralInvitations.FromSqlInterpolated($"SELECT * FROM fidelity_referral_invitations WHERE Id = {id} FOR UPDATE").AsNoTracking().SingleAsync(ct)
                : await db.ReferralInvitations.AsNoTracking().SingleAsync(x => x.Id == id, ct);
            if (invitation.InviterUserId == userId || invitation.RecipientUserId.HasValue && invitation.RecipientUserId != userId) continue;
            var business = await businesses.Negocios.AsNoTracking().SingleOrDefaultAsync(x => x.Id == invitation.NegocioId, ct);
            if (business is null || business.IsDeleted || !business.Activo) continue;
            var gift = await db.Tickets.SingleOrDefaultAsync(x => x.Id == invitation.RecipientTicketId, ct);
            if (gift is null || !gift.Activo || gift.ExpiresAtUtc <= DateTime.UtcNow) continue;
            bool newlyClaimed = !invitation.ClaimedAtUtc.HasValue;
            if (newlyClaimed)
            {
                gift.UserId = userId;
                gift.UpdatedAtUtc = DateTime.UtcNow;
                invitation.RecipientUserId = userId;
                invitation.ClaimedAtUtc = gift.UpdatedAtUtc;
                db.ReferralInvitations.Update(invitation);
                await db.SaveChangesAsync(ct);
            }
            // Repeatable repair of the separate business context, without granting marketing consent.
            var audience = await businesses.NegociosAudiencias.SingleOrDefaultAsync(x => x.NegocioId == invitation.NegocioId && x.UserId == userId, ct);
            if (audience is null)
            {
                businesses.NegociosAudiencias.Add(new NegocioAudiencia
                {
                    Id = Guid.NewGuid(), NegocioId = invitation.NegocioId, UserId = userId,
                    Activa = true, PermiteCorreosPromocionales = false, OrigenAlta = "referral",
                    UltimaActividadOrigen = "referral", FechaAltaUtc = gift.UpdatedAtUtc,
                    UltimaActividadUtc = gift.UpdatedAtUtc, CreatedAtUtc = gift.UpdatedAtUtc, UpdatedAtUtc = gift.UpdatedAtUtc
                });
                await businesses.SaveChangesAsync(ct);
            }
            if (transaction is not null) await transaction.CommitAsync(ct);
            if (newlyClaimed) await events.PublishReceivedAsync(gift, "referral", ct);
        }
    }

    // The caller holds the redeemed ticket row lock. This change is saved in the redemption transaction.
    public async Task<Ticket?> PrepareRewardAsync(Ticket redeemed, DateTime now, CancellationToken ct)
    {
        var invitation = await db.ReferralInvitations.SingleOrDefaultAsync(x => x.RecipientTicketId == redeemed.Id, ct);
        if (invitation is null || invitation.RewardTicketId.HasValue || invitation.RecipientUserId != redeemed.UserId ||
            invitation.InviterUserId == redeemed.UserId) return null;
        Ticket reward = TicketService.BuildAssignedTicket(redeemed, invitation.InviterUserId, now);
        reward.ParentTicketId = redeemed.ParentTicketId;
        reward.CodigoVisible = $"REF-{Guid.NewGuid():N}"[..20];
        // Both parties receive the original benefit; the inviter's validity starts at the friend's first redemption.
        reward.AvailableFromUtc = now;
        reward.ExpiresAtUtc = now.AddDays(redeemed.ValidezDiasDesdeAsignacion ?? 30);
        db.Tickets.Add(reward);
        invitation.RewardTicketId = reward.Id;
        invitation.RewardedAtUtc = now;
        return reward;
    }

    public async Task SendNextEmailAsync(CancellationToken ct)
    {
        if (!smtpOptions.Value.Enabled) return;
        DateTime now = DateTime.UtcNow;
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        var invitation = transaction is not null
            ? await db.ReferralInvitations.FromSqlInterpolated($"SELECT * FROM fidelity_referral_invitations WHERE EmailSentAtUtc IS NULL AND NextEmailAttemptAtUtc <= {now} AND EmailAttempts < 8 ORDER BY CreatedAtUtc LIMIT 1 FOR UPDATE SKIP LOCKED").SingleOrDefaultAsync(ct)
            : await db.ReferralInvitations.Where(x => x.EmailSentAtUtc == null && x.NextEmailAttemptAtUtc <= now && x.EmailAttempts < 8).OrderBy(x => x.CreatedAtUtc).FirstOrDefaultAsync(ct);
        if (invitation is null) return;
        var gift = await db.Tickets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == invitation.RecipientTicketId, ct);
        invitation.EmailAttempts++;
        invitation.NextEmailAttemptAtUtc = now.AddMinutes(Math.Pow(2, invitation.EmailAttempts));
        if (gift is not null && gift.ExpiresAtUtc > now)
        {
            string url = qrOptions.Value.PublicBaseUrl.TrimEnd('/') + "/portal/tickets";
            string benefit = gift.Tipo switch
            {
                TipoTicket.Porcentual => $"{gift.Valor}% de descuento",
                TipoTicket.ValorFijo => $"{gift.Valor} € de descuento",
                _ => gift.Nombre
            };
            string text = $"{invitation.InviterName} te ha invitado a {invitation.BusinessName} y te regala {benefit}: {gift.Nombre}.\n{gift.Descripcion}\n{gift.CondicionesUso}\n{gift.InstruccionesCanje}\n{gift.ToResponse().CondicionesValidacion}\nVálido hasta {gift.ExpiresAtUtc:dd/MM/yyyy HH:mm} UTC.\nEntra o regístrate en Dynamic con el correo que ha recibido esta invitación para ver tu ticket QR: {url}\nCuando lo uses en el local, tu amigo recibirá el mismo regalo.";
            try
            {
                await email.SendAsync(new EmailMessage
                {
                    ToEmail = invitation.RecipientEmail, Subject = $"Te han invitado a {invitation.BusinessName} · Dynamic",
                    TextBody = text, HtmlBody = $"<h1>¡Un amigo te ha hecho un regalo!</h1><p>{WebUtility.HtmlEncode(text).Replace("\n", "<br>")}</p><p><a href=\"{WebUtility.HtmlEncode(url)}\">Ver mi regalo en Dynamic</a></p>"
                }, ct);
                invitation.EmailSentAtUtc = DateTime.UtcNow;
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // Persist the retry schedule; delivery survives restarts and transient SMTP failures.
            }
        }
        else invitation.EmailAttempts = 8;
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
    }

    private Task<bool> IsMemberAsync(Guid businessId, Guid userId, CancellationToken ct) =>
        businesses.NegociosAudiencias.AsNoTracking().AnyAsync(x => x.NegocioId == businessId && x.UserId == userId && x.Activa && x.FechaBajaUtc == null, ct);

    private async Task<bool> HasBusinessHistoryAsync(Guid businessId, Guid userId, CancellationToken ct) =>
        await businesses.NegociosAudiencias.AnyAsync(x => x.NegocioId == businessId && x.UserId == userId, ct) ||
        await businesses.NegociosUsuariosVinculaciones.AnyAsync(x => x.NegocioId == businessId && x.UserId == userId, ct) ||
        await db.Tickets.AnyAsync(x => x.NegocioId == businessId && x.UserId == userId, ct) ||
        await db.Points.AnyAsync(x => x.NegocioId == businessId && x.UserId == userId, ct) ||
        await db.WelcomeTicketClaims.AnyAsync(x => x.NegocioId == businessId && x.UserId == userId, ct);

    private async Task<Ticket?> GetTemplateAsync(Guid businessId, CancellationToken ct)
    {
        bool available = await businesses.Negocios.AnyAsync(x => x.Id == businessId && !x.IsDeleted && x.Activo && x.PublicadoPortal, ct);
        if (!available) return null;
        DateTime now = DateTime.UtcNow;
        return await db.Tickets.AsNoTracking().SingleOrDefaultAsync(x => x.NegocioId == businessId && x.EsPlantilla &&
            x.UserId == null && x.CategoriaEnvioEspecial == CategoriaEnvioTicket.InvitacionClienteNuevo && x.Activo && x.Publicado &&
            (x.AvailableFromUtc == null || x.AvailableFromUtc <= now) && x.ExpiresAtUtc > now, ct);
    }
}
