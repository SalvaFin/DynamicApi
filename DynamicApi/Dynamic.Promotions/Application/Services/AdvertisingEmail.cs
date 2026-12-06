using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dynamic.Notify.Application.Models;
using Dynamic.Promotions.Application.Options;
using Dynamic.Promotions.Domain.Entities;

namespace Dynamic.Promotions.Application.Services;

public record EmailBlock(string Kind, string Text, string Url, string Color, string Background,
    string Align, int Size, int Padding, bool Bold);
public record EmailDesign(string Background, string Font, List<EmailBlock> Blocks);

public static class AdvertisingEmail
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static bool Color(string? value) => value is not null && Regex.IsMatch(value, @"\A#[0-9a-fA-F]{6}\z");
    private static bool Https(string? url) => url?.Length <= 2048 &&
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.UserInfo == "";

    public static bool Valid(EmailDesign? design) =>
        design is not null && Color(design.Background) && design.Font is "Arial" or "Georgia" or "Verdana" &&
        design.Blocks is { Count: > 0 and <= 50 } && design.Blocks.Any(b => b?.Kind is "title" or "text" or "image" or "button") &&
        design.Blocks.All(b => b is not null && b.Kind is "title" or "text" or "image" or "button" or "divider" or "space" &&
            Color(b.Color) && Color(b.Background) && b.Align is "left" or "center" or "right" &&
            b.Size is >= 12 and <= 56 && b.Padding is >= 0 and <= 48 &&
            b.Text is { Length: <= 5000 } && (b.Kind is not ("title" or "text" or "button") || !string.IsNullOrWhiteSpace(b.Text)) &&
            (b.Kind is "button" or "image" ? Https(b.Url) : string.IsNullOrEmpty(b.Url)));

    public static EmailMessage Build(AdvertisingDelivery delivery, PromotionEmailOptions options)
    {
        var campaign = delivery.Campaign;
        var design = JsonSerializer.Deserialize<EmailDesign>(campaign.DesignJson, Json)!;
        string unsub = $"{options.PublicApiBaseUrl.TrimEnd('/')}/api/advertising/unsubscribe/{delivery.UnsubscribeToken:D}";
        string claim = $"{options.AppBaseUrl.TrimEnd('/')}/portal/publicidad/{delivery.Id:D}";
        var rows = new StringBuilder();
        var plain = new StringBuilder().AppendLine(campaign.BusinessName);
        foreach (var block in design.Blocks)
        {
            string content = WebUtility.HtmlEncode(block.Text).Replace("\r\n","\n").Replace("\n","<br>");
            string url = WebUtility.HtmlEncode(block.Url);
            string element = block.Kind switch
            {
                "image" => $"<img src=\"{url}\" alt=\"{WebUtility.HtmlEncode(block.Text)}\" width=\"576\" style=\"width:100%;max-width:576px;height:auto;display:inline-block\">",
                "button" => $"<a href=\"{url}\" style=\"display:inline-block;padding:12px 20px;border:2px solid {block.Color};border-radius:8px;color:{block.Color};text-decoration:none\">{content}</a>",
                "divider" => $"<hr style=\"border:0;border-top:1px solid {block.Color}\">",
                "space" => "&nbsp;",
                _ => content
            };
            rows.Append($"<tr><td align=\"{block.Align}\" style=\"background:{block.Background};color:{block.Color};text-align:{block.Align};font-size:{block.Size}px;line-height:1.4;font-weight:{(block.Bold ? 700 : 400)};padding:{block.Padding}px;overflow-wrap:anywhere\">{element}</td></tr>");
            plain.AppendLine(block.Text);
            if (block.Kind == "button") plain.AppendLine(block.Url);
        }
        if (campaign.TicketJson is not null)
        {
            rows.Append($"<tr><td align=\"center\" style=\"background:white;padding:24px\"><a href=\"{WebUtility.HtmlEncode(claim)}\" style=\"background:#602da2;color:white;border-radius:8px;padding:14px 22px;display:inline-block\">Recibir mi ticket en Dynamic</a></td></tr>");
            plain.AppendLine($"Recibir mi ticket en Dynamic: {claim}");
        }
        string footer = $"Publicidad de {campaign.BusinessName} · {options.CompanyName} {options.CompanyAddress}".Trim();
        return new EmailMessage
        {
            ToEmail = delivery.Email, Subject = campaign.Subject, ListUnsubscribeUrl = unsub,
            TextBody = plain.AppendLine(footer).AppendLine($"Dar de baja la publicidad de este negocio: {unsub}").ToString(),
            HtmlBody = $"""
                <!doctype html><html lang="es"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width"></head>
                <body style="margin:0;background:{design.Background};font-family:{design.Font},sans-serif"><table role="presentation" width="100%" cellpadding="0" cellspacing="0"><tr><td align="center" style="padding:20px 8px">
                <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="max-width:624px;font-family:{design.Font},sans-serif">{rows}
                <tr><td style="padding:18px;background:#f4f4f5;color:#454550;font:12px Arial">{WebUtility.HtmlEncode(footer)}<br><a href="{WebUtility.HtmlEncode(unsub)}">Dar de baja la publicidad de este negocio</a></td></tr>
                </table></td></tr></table></body></html>
                """
        };
    }
}
