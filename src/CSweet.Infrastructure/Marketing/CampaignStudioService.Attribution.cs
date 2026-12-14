using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Contracts.Marketing;
using CSweet.Domain.Core;
using CSweet.Domain.Communications;
using CSweet.Domain.Notifications;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

using Microsoft.AspNetCore.DataProtection;

namespace CSweet.Infrastructure.Marketing;

public sealed partial class CampaignStudioService
{
    private IDataProtector Contacts => protection.CreateProtector("CSweet.Campaigns.Contact.v1");
    private async Task<LinkReport[]> Reports(CampaignWorkspace row,CancellationToken ct)
    {
        var links = await db.Set<CampaignLink>().AsNoTracking().Where(x => x.OrganizationId == row.OrganizationId &&
            x.OwnerId == row.OwnerId).ToArrayAsync(ct);
        if (links.Length == 0) return [];
        var totals = await db.Set<CampaignSignal>().AsNoTracking().Where(x => x.OrganizationId == row.OrganizationId)
            .GroupBy(x => x.LinkId).Select(g => new { Id = g.Key, Orders = g.Count(x => x.Kind != "lead"),
                Leads = g.Count(x => x.Kind == "lead"), New = g.Count(x => x.NewCustomer),
                Imported = g.Count(x => x.Kind == "import"), Revenue = g.Sum(x => x.Revenue) }).ToDictionaryAsync(x => x.Id,ct);
        var leads = await db.Set<CampaignSignal>().AsNoTracking().Where(x => x.OrganizationId == row.OrganizationId && x.Kind == "lead")
            .OrderByDescending(x => x.At).Take(200).ToListAsync(ct);
        return links.Select(x =>
        {
            var t = totals.GetValueOrDefault(x.Id);
            return new LinkReport(x.Id,x.CampaignId,Read<TrackingPage>(x.Content),x.Active,
                PublicOrigin == null ? "" : $"{PublicOrigin}/campaigns/visit/{x.Id:N}",x.Visits,x.Clicks,
                t?.Leads ?? 0,t?.Orders ?? 0,t?.New ?? 0,t?.Revenue ?? 0,
                leads.Where(l => l.LinkId == x.Id).Select(l => new LeadContact(l.Id,Contacts.Unprotect(l.Evidence),l.At)).ToArray(),t?.Imported ?? 0);
        }).ToArray();
    }

    private async Task<Guid> Track(CampaignWorkspace row,MarketingBoard b,MarketingAction a,CancellationToken ct)
    {
        var links = db.Set<CampaignLink>().Where(x => x.OrganizationId == row.OrganizationId && x.OwnerId == row.OwnerId);
        if (a.Action == "page" && a.Page is { } input)
        {
            var c = Find(b,a.CampaignId ?? Guid.Empty);
            if (c.Paused || b.Policy.Paused || b.Policy.Mode is "Advisory" or "Draft")
                throw new ArgumentException("Enable publication before creating a public page.");
            if (await links.CountAsync(ct) >= 300) throw new ArgumentException("Link limit reached.");
            var website = Short(input.Destination,1000);
            if (website != "" && (!Uri.TryCreate(website,UriKind.Absolute,out var url) || url.Scheme != "https" ||
                url.IsLoopback || url.UserInfo != "" || url.HostNameType != UriHostNameType.Dns || !url.Host.Contains('.')))
                throw new ArgumentException("Use a public HTTPS website.");
            var promo = Short(input.Promo,40).ToUpperInvariant();
            if (promo != "" && (await links.Where(l => l.Active).Select(l => l.Content).ToListAsync(ct))
                .Any(json => Read<TrackingPage>(json).Promo == promo)) throw new ArgumentException("Choose a unique promotion code.");
            var page = new TrackingPage(Required(input.Source,80,"a source"),CSweet.Application.Common.AuthoredText.Required(input.Title, "a headline"),
                CSweet.Application.Common.AuthoredText.Required(input.Copy, "the public offer"),website,promo,input.CollectLeads,Short(input.Variant,50));
            db.Add(new CampaignLink { Id=Guid.NewGuid(),OrganizationId=row.OrganizationId,OwnerId=row.OwnerId,
                CampaignId=c.Id,Content=Json(page),Active=true });
            return c.Id;
        }
        if (a.Action == "forget")
        {
            var contact = await db.Set<CampaignSignal>().SingleOrDefaultAsync(x => x.Id == a.Id &&
                x.OrganizationId == row.OrganizationId && x.Kind == "lead" && links.Any(l => l.Id == x.LinkId),ct)
                ?? throw new ArgumentException("Contact unavailable.");
            db.Remove(contact);
            return await links.Where(x => x.Id == contact.LinkId).Select(x => x.CampaignId).SingleAsync(ct);
        }
        var link = await links.SingleOrDefaultAsync(x => x.Id == a.Id,ct) ?? throw new ArgumentException("Select the source.");
        if (a.Action == "disableLink") { link.Active=false; link.KeyHash=null; }
        else if (a.Order != null) await AddOrder(link,a.Order,"manual",ct);
        else throw new ArgumentException("Order details are required.");
        return link.CampaignId;
    }

    private async Task AddOrder(CampaignLink link,Conversion order,string kind,CancellationToken ct)
    {
        var key = Hash("order:"+Required(order.Order,150,"a unique order reference").ToUpperInvariant());
        if (await db.Set<CampaignSignal>().AnyAsync(x => x.OrganizationId == link.OrganizationId && x.Key == key,ct))
            throw new ArgumentException("This order has already been counted.");
        db.Add(new CampaignSignal { Id=Guid.NewGuid(),OrganizationId=link.OrganizationId,LinkId=link.Id,
            Kind=kind,Key=key,Evidence=Required(order.Evidence,500,"the source of this sale"),Revenue=Amount(order.Revenue),
            NewCustomer=order.NewCustomer,At=Now });
    }

    public async Task<string> Rotate(Guid org,Guid user,Guid id,CancellationToken ct)
    {
        var owner = await Authorize(org,user,ct);
        var link = await db.Set<CampaignLink>().SingleOrDefaultAsync(x => x.Id == id && x.OrganizationId == org &&
            x.OwnerId == owner && x.Active,ct) ?? throw new ArgumentException("Active link required.");
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        link.KeyHash = Hash(secret);
        await db.SaveChangesAsync(ct);
        return secret;
    }

    public async Task<TrackingPage?> Visit(Guid id,string action,string? value,Conversion? order,CancellationToken ct)
    {
        var link = await db.Set<CampaignLink>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.Active,ct);
        if (link == null || !await Owners(link.OrganizationId).AnyAsync(x => x.Id == link.OwnerId,ct)) return null;
        var row = await db.Set<CampaignWorkspace>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == link.OrganizationId && x.OwnerId == link.OwnerId,ct);
        if (row == null) return null;
        var b = Read<MarketingBoard>(row.Content);
        if (b.Policy.Paused || b.Policy.Mode is "Advisory" or "Draft" || Find(b,link.CampaignId).Paused) return null;
        var page = Read<TrackingPage>(link.Content);
        var query = db.Set<CampaignLink>().Where(x => x.Id == id && x.Active);
        if (action == "view") await query.ExecuteUpdateAsync(s => s.SetProperty(x => x.Visits,x => x.Visits + 1),ct);
        else if (action == "click" && !string.IsNullOrWhiteSpace(page.Destination))
            await query.ExecuteUpdateAsync(s => s.SetProperty(x => x.Clicks,x => x.Clicks + 1),ct);
        else if (action == "lead" && page.CollectLeads)
        {
            var email = Required(value,254,"an email address").ToLowerInvariant();
            if (!System.Net.Mail.MailAddress.TryCreate(email,out var address) || address.Address != email)
                throw new ArgumentException("Check the email address.");
            var key = Hash($"lead:{id:N}:{email}");
            if (!await db.Set<CampaignSignal>().AnyAsync(x => x.OrganizationId == link.OrganizationId && x.Key == key,ct))
            {
                db.Add(new CampaignSignal { Id=Guid.NewGuid(),OrganizationId=link.OrganizationId,LinkId=id,Key=key,
                    Kind="lead",Evidence=Contacts.Protect(email),At=Now });
                await db.SaveChangesAsync(ct);
            }
        }
        else if (action == "order" && order != null && link.KeyHash != null && value?.Length == 64 &&
            CryptographicOperations.FixedTimeEquals(Convert.FromHexString(link.KeyHash),Convert.FromHexString(Hash(value))))
        {
            await AddOrder(link,order,"import",ct);
            await db.SaveChangesAsync(ct);
        }
        else return null;
        return page;
    }
}
