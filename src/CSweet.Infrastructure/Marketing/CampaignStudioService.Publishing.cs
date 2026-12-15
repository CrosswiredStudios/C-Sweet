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

namespace CSweet.Infrastructure.Marketing;

public sealed partial class CampaignStudioService
{
    private async Task<MediaAsset> Media(CampaignWorkspace row,Guid id,CancellationToken ct)
    {
        var chats = db.ConversationParticipants.Where(p => p.OrganizationUserId == row.OwnerId && p.LeftAt == null)
            .Select(p => p.ConversationId);
        return await db.MediaAssets.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id && a.OrganizationId == row.OrganizationId &&
            (a.GenAiJobId != null && a.GenAiJob!.ConversationId != null && chats.Contains(a.GenAiJob.ConversationId.Value) &&
                a.GenAiJob.Status == GenAiJobStatus.Succeeded ||
             a.GenAiJobId == null && db.ConversationMessageAttachments.Any(x => x.OrganizationId == row.OrganizationId &&
                x.MediaAssetId == id && chats.Contains(x.ConversationId))),ct)
            ?? throw new ArgumentException("Choose a file from one of your active conversations.");
    }

    private static bool WithinPolicy(MarketingPolicy policy,CampaignPost post) =>
        policy.Mode is "Managed" or "Budget" && policy.Until >= post.Due &&
        policy.Networks.Split(',',StringSplitOptions.TrimEntries).Contains(post.Account?.Network,StringComparer.OrdinalIgnoreCase);
    private async Task<bool> ValidConnection(CampaignPost p, CancellationToken ct)
    {
        if (p.Account == null || p.Publisher == null) return false;
        var c = await db.PluginConnections.AsNoTracking().SingleOrDefaultAsync(x => x.AgentInstallationId == p.Publisher &&
            x.DeclarationId == p.Account.Connection && x.Status == PluginConnectionStatus.Connected,ct);
        return c != null && Hash($"{c.Id:N}.{c.UpdatedAt.UtcTicks}") == p.Account.Version;
    }

    private async Task<(Guid,string)> EditPost(CampaignWorkspace row, MarketingBoard b, MarketingAction a, CancellationToken ct)
    {
        var org = row.OrganizationId;
        var zone = await Zone(org,ct);
        var tz = TimeZoneInfo.FindSystemTimeZoneById(zone);
        DateOnly Day(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at,tz).DateTime);
        var campaign = Find(b,a.CampaignId ?? Guid.Empty);
        var item = b.Posts.SingleOrDefault(p => p.CampaignId == campaign.Id && p.Id == a.Id);
        if (a.Action == "post" && a.Post is { } edit)
        {
            if (b.Policy.Mode == "Advisory") throw new ArgumentException("Choose draft or publishing access first.");
            if (a.Id == Guid.Empty)
            {
                item = new() { Id = Guid.NewGuid(),CampaignId = campaign.Id };
                b.Posts.Insert(0,item);
            }
            if (item == null || !item.Editable) throw new ArgumentException("Stop the scheduled version before editing.");
            if (item.Caption != "" || item.MediaId != null)
                item.History = item.History.Prepend(new(Now,item.Caption,item.MediaId,item.Channel,item.MediaName)
                    { Format = item.Format, Generated = item.Generated }).Take(12).ToList();
            item.Caption = edit.Stage == "Draft" && edit.MediaId != null && string.IsNullOrWhiteSpace(edit.Caption)
                ? "" : CSweet.Application.Common.AuthoredText.Required(edit.Caption, "a caption");
            item.Creative = edit.Creative?.Trim() ?? "";
            item.Account = edit.Account == null ? null : b.Directories.SingleOrDefault(x => x.Installation == edit.Publisher)?
                .Accounts.SingleOrDefault(x => x == edit.Account) ?? throw new ArgumentException("Refresh accounts and choose a destination.");
            item.Publisher = item.Account == null ? null : edit.Publisher;
            item.Channel = item.Account?.Network ?? Required(edit.Channel,60,"a channel");
            if (a.LocalTime is not { Kind: DateTimeKind.Unspecified } time || tz.IsInvalidTime(time) || tz.IsAmbiguousTime(time))
                throw new ArgumentException("Choose a business time outside a clock change.");
            item.Due = new DateTimeOffset(time,tz.GetUtcOffset(time)).ToUniversalTime();
            item.Zone = zone;
            var media = edit.MediaId is Guid asset ? await Media(row,asset,ct) : null;
            item.MediaId = media?.Id; item.MediaName = media?.FileName; item.MediaHash = media?.Sha256;
            item.Format = media?.ContentType;
            item.Generated = media != null && (media.GenAiJobId != null || edit.Generated);
            item.RightsConfirmed = false;
            item.Stage = edit.Stage == "Review" ? "Review" : "Draft";
            item.Claim = item.Decision = null; item.CheckAt = null; item.Container = item.Note = null; item.Checks = 0;
            return (campaign.Id,$"Saved {item.Channel} · {item.Stage}");
        }
        if (a.Action == "managed")
        {
            var batch = b.Posts.Where(x => x.CampaignId == campaign.Id && x.Stage == "Review").ToArray();
            if (batch.Length == 0 || batch.Any(x => !WithinPolicy(b.Policy,x))) throw new ArgumentException("Some review items fall outside the policy.");
            foreach (var post in batch) await Schedule(post,false);
            return (campaign.Id,$"Approved {batch.Length} reviewed posts under the policy");
        }
        if (item == null) throw new ArgumentException("Select the latest post.");
        if (a.Action == "stop" && item.Waiting)
        {
            item.Stage = "Draft"; item.Note = "Stopped"; item.Decision = null;
        }
        else if (a.Action == "verify" && item.Stage is "Accepted" or "Unconfirmed" or "Reminded")
        {
            item.Note = CSweet.Application.Common.AuthoredText.Required(a.Text, "publication evidence");
            item.Stage = "Verified by owner";
        }
        else if (a.Action == "inbox" && item.Stage is "Accepted" or "Verified by owner" && item.Account?.Network == "mastodon" && item.Receipt != null)
        {
            item.CheckAt = Now; Wake(org,item.Publisher!.Value,Now);
        }
        else if (a.Action is "schedule" or "remind" && item.Editable)
            await Schedule(item,a.Action == "remind");
        else throw new ArgumentException("This post has already changed. Check its delivery status.");
        return (campaign.Id,$"{a.Action} · {item.Channel} · {item.Due:u} · {item.Id:N}");

        async Task Schedule(CampaignPost post,bool reminder)
        {
            if (string.IsNullOrWhiteSpace(post.Caption)) throw new ArgumentException("Add a caption before scheduling.");
            if (b.Policy.Paused || campaign.Paused || post.Zone != zone || post.Due < Now.AddMinutes(1) ||
                post.Due > Now.AddYears(1) || Day(post.Due) > campaign.Ends)
                throw new ArgumentException("Check pauses, the business time zone and the campaign dates. Choose a future time.");
            if (!reminder)
            {
                if (b.Policy.Mode is "Advisory" or "Draft" || post.Account == null ||
                    !await ValidConnection(post,ct) || !(await Agents(org,ct)).Any(x => x.Installation == post.Publisher && x.Publisher))
                    throw new ArgumentException("Publishing needs an enabled account. Refresh accounts or choose a reminder.");
                if (b.Policy.Mode is "Managed" or "Budget" && !WithinPolicy(b.Policy,post))
                    throw new ArgumentException("The destination or date falls outside your policy.");
                if (b.Posts.Count(p => p != post && p.Account != null && p.Stage is "Scheduled" or "Sending" or "Processing" or "Accepted" or "Unconfirmed" or "Verified by owner" &&
                    Day(p.Due) == Day(post.Due)) >= b.Policy.DailyLimit) throw new ArgumentException("Daily posting limit reached.");
                if (post.MediaId is Guid asset)
                {
                    if (a.Text != "rights" || PublicOrigin == null || (await Media(row,asset,ct)).Sha256 != post.MediaHash ||
                        post.Format is not ("image/jpeg" or "image/png" or "video/mp4") || post.Generated)
                        throw new ArgumentException("Check media rights, format and public hosting. Use a manual reminder for generated media and disclosure controls.");
                    post.RightsConfirmed = true;
                }
                Wake(org,post.Publisher!.Value,post.Due);
            }
            post.Stage = reminder ? "Reminder" : "Scheduled"; post.Decision = Guid.NewGuid();
            post.Note = post.Container = null; post.CheckAt = null; post.Checks = 0; post.Claim = null;
            campaign.Status = "Active";
        }
    }

    public async Task<Guid?> ResolveAsset(Guid org, Guid post, Guid claim, CancellationToken ct)
    {
        var row = await db.Set<CampaignWorkspace>().AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == org,ct);
        if (row == null || !await Owners(org).AnyAsync(x => x.Id == row.OwnerId,ct)) return null;
        var b = Read<MarketingBoard>(row.Content);
        var p = b.Posts.SingleOrDefault(x => x.Id == post && x.Decision == claim && x.RightsConfirmed &&
            x.Stage is "Sending" or "Processing" or "Accepted" && x.Due <= Now && x.Due.AddMinutes(35) >= Now);
        if (p?.MediaId is not Guid id || b.Policy.Paused || Find(b,p.CampaignId).Paused) return null;
        try { return (await Media(row,id,ct)).Sha256 == p.MediaHash ? id : null; }
        catch (ArgumentException) { return null; }
    }

    public async Task<PublicationResponse> Broker(Guid org,Guid installation, PublicationRequest request,CancellationToken ct)
    {
        var row = await db.Set<CampaignWorkspace>().SingleOrDefaultAsync(x => x.OrganizationId == org,ct);
        if (row == null) return new(AllowStandalone:request.Action=="standalone");
        if (!await Owners(org).AnyAsync(x => x.Id == row.OwnerId,ct) ||
            !(await Agents(org,ct)).Any(a => a.Installation == installation && a.Publisher))
            throw new UnauthorizedAccessException("An active publisher and owner are required.");
        var board = Read<MarketingBoard>(row.Content);
        if (request.Action == "standalone")
            return new(AllowStandalone:!board.PolicyConfigured && !board.Policy.Paused);
        var directory = board.Directories.SingleOrDefault(x => x.Installation == installation);
        var discovery = directory is {Received:null} && directory.Requested > Now.AddMinutes(-30);
        bool Inbox(CampaignPost p) => p.CheckAt != null && p.Stage is "Accepted" or "Verified by owner";
        bool Ready(CampaignPost p) => p.Publisher == installation && (Inbox(p) ||
            p.Stage is "Scheduled" or "Processing" && p.Due <= Now && (p.CheckAt == null || p.CheckAt <= Now));
        if (request.Action == "pending")
            return new(discovery,board.Posts.Where(Ready).OrderBy(x => x.Due).Take(10).Select(x => x.Id).ToArray(),
                RequestId:directory?.RequestId);
        if (request.Action == "accounts")
        {
            if (!discovery || directory!.RequestId != request.Id) return new();
            var accounts = request.Accounts ?? [];
            if (accounts.Length > 80 || accounts.Any(a => a == null || Json(a).Length > 1600 ||
                string.IsNullOrWhiteSpace(a.Id) || string.IsNullOrWhiteSpace(a.Name) || string.IsNullOrWhiteSpace(a.Network) ||
                string.IsNullOrWhiteSpace(a.Connection) || string.IsNullOrWhiteSpace(a.Version)) || accounts.Distinct().Count() != accounts.Length)
                throw new ArgumentException("Invalid account list.");
            board.Directories[board.Directories.IndexOf(directory)] = directory with { Received = Now, Accounts = accounts };
            await Commit(row,board,ct);
            return new();
        }
        var post = board.Posts.SingleOrDefault(p => p.Id == request.Id && p.Publisher == installation);
        if (post?.Account == null || post.Decision == null) return new();
        var c = Find(board,post.CampaignId);
        if (request.Action == "claim" && Ready(post))
        {
            bool inbox = Inbox(post);
            var valid = await ValidConnection(post,ct) && !board.Policy.Paused && !c.Paused;
            if (!inbox) valid &= post.Due.AddMinutes(30) > Now && post.Zone == await Zone(org,ct) &&
                (board.Policy.Mode == "Reviewed" || WithinPolicy(board.Policy,post) && board.Policy.Until >= Now);
            string? url = null;
            if (!inbox && post.MediaId is Guid asset)
            {
                try { valid &= PublicOrigin != null && post.RightsConfirmed && (await Media(row,asset,ct)).Sha256 == post.MediaHash; }
                catch (ArgumentException) { valid = false; }
                var ext = post.Format switch { "image/jpeg" => "jpg", "image/png" => "png", _ => "mp4" };
                url = $"{PublicOrigin}/campaigns/media/{org:N}/{post.Id:N}/{post.Decision:N}.{ext}";
            }
            if (!valid)
            {
                if (!inbox) post.Stage = "Held";
                post.Note = "Recheck the account, time, approval or media access.";
                post.CheckAt = null;
                await Commit(row,board,ct);
                return new();
            }
            var claim = Guid.NewGuid();
            post.Claim = claim;
            if (!inbox) post.Stage = "Sending";
            post.CheckAt = null;
            // Commit the exclusive claim before handing out a single external operation.
            await Commit(row,board,ct);
            return new(Work:new(post.Id,claim,post.Account,post.Caption,url,post.Container,
                post.Due.AddMinutes(30),inbox ? post.Receipt : null));
        }
        if (request.Action != "result" || post.Claim == null || post.Claim != request.Claim ||
            post.Stage is not ("Sending" or "Accepted" or "Verified by owner")) return new();
        post.Claim = null;
        if (post.Stage is "Accepted" or "Verified by owner")
        {
            foreach (var r in (request.Replies ?? []).Take(30))
            {
                var key = Hash($"{installation}:{post.Account.Network}:{r.ExternalId}");
                if (!board.Entries.Any(x => x.Kind == "Inbox" && x.Source == key))
                    board.Entries.Insert(0,new() { Id=Guid.NewGuid(),CampaignId=c.Id,Kind="Inbox",Source=key,
                        Title=Required(r.Author,160,"an author"),Detail=CSweet.Application.Common.AuthoredText.Required(r.Body, "a reply"),Created=Now });
            }
            post.Note = request.Replies == null ? "Replies unavailable." : $"Replies checked {Now:u}";
        }
        else if (post.Stage == "Sending")
        {
            if (request.Outcome == "Processing" && ++post.Checks <= 4 && Now.AddMinutes(2) < post.Due.AddMinutes(30) &&
                !board.Policy.Paused && !c.Paused)
            {
                post.Container = Required(request.Container,180,"a processing reference");
                post.Stage = "Processing"; post.CheckAt = Now.AddMinutes(2);
                Wake(org,installation,post.CheckAt.Value);
            }
            else
            {
                post.Stage = request.Outcome switch
                {
                    "Accepted" when !string.IsNullOrWhiteSpace(request.Receipt) => "Accepted",
                    "Declined" => "Declined", "Held" or "Processing" => "Held", _ => "Unconfirmed"
                };
                post.Receipt = post.Stage == "Accepted" ? Short(request.Receipt,200) : null;
                post.Note = post.Stage switch
                {
                    "Accepted" => "Network receipt received. Check visibility on the account.",
                    "Unconfirmed" => "Check the account before attempting a replacement.",
                    _ => "Check the format, permissions and publishing window."
                };
                Notify(row,$"{c.Name} · {post.Stage}",post.Note);
            }
        }
        await Commit(row,board,ct);
        return new();
    }

    public async Task Review(Guid org,CancellationToken ct)
    {
        var row = await db.Set<CampaignWorkspace>().SingleOrDefaultAsync(x => x.OrganizationId == org && x.NextReview <= Now,ct);
        if (row == null) return;
        var b = Read<MarketingBoard>(row.Content);
        var active = await Owners(org).AnyAsync(x => x.Id == row.OwnerId,ct);
        if (!active) { Halt(b); b.Policy.Paused=true; }
        foreach (var p in b.Posts.Where(x => x.Stage == "Reminder" && x.Due <= Now ||
            x.Stage is "Sending" or "Processing" or "Scheduled" && x.Due.AddMinutes(31) <= Now))
        {
            p.Stage = p.Stage == "Reminder" ? "Reminded" : p.Stage == "Sending" ? "Unconfirmed" : "Held";
            p.Claim = null;
            if (active) Notify(row,$"{p.Channel} · {p.Stage}",p.Stage == "Reminded"
                ? "Your private posting reminder is due. Open Marketing to copy the post." : "Check the destination before rescheduling.");
        }
        if (active && !b.Policy.Paused)
        {
            var open=b.Campaigns.Where(c=>!c.Paused).Select(c=>c.Id).ToHashSet();
            foreach(var e in b.Entries.Where(e=>!e.Closed && e.Reminder<=Now && open.Contains(e.CampaignId)).Take(20))
            {
                Notify(row,$"Review · {e.Kind}",e.Title);
                e.Reminder=null;
            }
            if (b.NextWeeklyReview<=Now && open.Count>0)
                Notify(row,"Weekly marketing review","Review new customers, costs and upcoming campaigns with your team.");
        }
        if (b.NextWeeklyReview<=Now) b.NextWeeklyReview=Now.AddDays(7);
        await Commit(row,b,ct);
    }
}
