using CSweet.Contracts.Marketing;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Marketing;

public sealed partial class CampaignStudioService
{
    private Task<bool> CommercialAccess(CampaignWorkspace row,Guid artist,Guid room,CancellationToken ct) =>
        db.CoreConversations.AsNoTracking().AnyAsync(c=>c.Id==room && c.OrganizationId==row.OrganizationId &&
            c.ArchivedAt==null && c.WorkstreamId==null && c.IsPrivate && c.Kind==ConversationKind.DirectHumanAgent &&
            c.Participants.Count(p=>p.LeftAt==null)==2 &&
            c.Participants.Any(p=>p.OrganizationUserId==artist && p.LeftAt==null) &&
            c.Participants.Any(p=>p.OrganizationUserId==row.OwnerId && p.LeftAt==null),ct);

    private async Task CheckSources(CampaignWorkspace row,Guid room,IEnumerable<Guid> ids,bool clips,CancellationToken ct)
    {
        var expected=ids.Distinct().ToArray();
        var files=await db.MediaAssets.AsNoTracking().Where(a=>expected.Contains(a.Id) && a.OrganizationId==row.OrganizationId &&
            a.WorkstreamId==null && (a.GenAiJobId==null && !clips ||
                a.GenAiJob!.OrganizationId==row.OrganizationId && a.GenAiJob.ConversationId==room &&
                a.GenAiJob.WorkstreamId==null && a.GenAiJob.Status==GenAiJobStatus.Succeeded))
            .Select(a=>a.ContentType).ToArrayAsync(ct);
        if (files.Length!=expected.Length || files.Any(t=>clips ? t!="video/mp4" : t is not ("image/png" or "image/jpeg" or "image/webp")))
            throw new ArgumentException("Choose available product photos or accepted clips from this private conversation.");
    }

    private async Task<CommercialProgress> Progress(CampaignWorkspace row,CommercialBoard board,MarketingAgent[] agents,CancellationToken ct)
    {
        var brief=board.Pending!;
        var id=brief.RequestId;
        var artist=agents.FirstOrDefault(a=>a.Id==board.ArtistId && a.Skills.Contains(CommercialBrief.Capability));
        if (artist==null || !await CommercialAccess(row,board.ArtistId,board.ConversationId,ct))
            return new(id,"Unavailable",Detail:"Restore the artist and private conversation to check this request.");
        var key=$"communication-message:{row.OwnerId:N}:{id:N}";
        var msg=await db.CoreConversationMessages.AsNoTracking().Include(m=>m.Attachments).SingleOrDefaultAsync(m=>
            m.ConversationId==board.ConversationId && m.SenderOrganizationUserId==row.OwnerId && m.IdempotencyKey==key,ct);
        if (msg==null) return new(id,"Ready to send");
        if (msg.Content!=brief.ToMessage() || !msg.Attachments.Select(a=>a.MediaAssetId).ToHashSet()
            .SetEquals(brief.Parts.Select(p=>p.AssetId))) return new(id,"Mismatch");
        var jobs=await db.GenAiJobs.AsNoTracking().Where(j=>j.OrganizationId==row.OrganizationId &&
            j.WorkstreamId==null && j.ConversationId==board.ConversationId && j.MessageId==msg.Id &&
            j.AgentInstallationId==artist.Installation).Take(2).ToArrayAsync(ct);
        if (jobs.Length>1) return new(id,"Mismatch");
        if (jobs.Length==0)
        {
            var turn=await db.ChatTurns.AsNoTracking().SingleOrDefaultAsync(t=>t.ConversationId==board.ConversationId && t.OrganizationId==row.OrganizationId &&
                t.UserMessageId==msg.Id && t.TargetAgentOrganizationUserId==board.ArtistId,ct);
            return turn?.Status.ToString() is "Failed" or "Cancelled" or "Completed" or "CompletedWithWarnings"
                ? new(id,"Declined",Detail:"Check the artist's response in Communications before retrying.")
                : new(id,"Sent");
        }
        var job=jobs[0];
        if (job.Status!=GenAiJobStatus.Succeeded) return new(id,job.Status.ToString(),Detail:job.ErrorCode);
        var files=await db.MediaAssets.AsNoTracking().Where(a=>a.OrganizationId==row.OrganizationId && a.GenAiJobId==job.Id &&
            a.WorkstreamId==null && a.ContentType=="video/mp4" && a.Width==brief.Width && a.Height==brief.Height)
            .Take(2).ToArrayAsync(ct);
        return files is [var file] && file.DurationSeconds is double duration &&
            Math.Abs(duration-brief.Parts.Sum(p=>p.Seconds))<=.06 ? new(id,"Review",file.Id)
            : new(id,"Invalid output",Detail:"Check the output size, duration and format in the media library.");
    }

    private async Task<string> Commercial(CampaignWorkspace row,MarketingBoard b,Guid campaign,CommercialEdit edit,CancellationToken ct)
    {
        Find(b,campaign);
        var agents=await Agents(row.OrganizationId,ct);
        if (edit.BoardId==Guid.Empty || !agents.Any(a=>a.Id==edit.ArtistId && a.Skills.Contains(CommercialBrief.Capability)) ||
            !await CommercialAccess(row,edit.ArtistId,edit.ConversationId,ct))
            throw new ArgumentException("Select an available commercial artist and open the private conversation.");
        var board=b.Commercials.SingleOrDefault(x=>x.CampaignId==campaign && x.ArtistId==edit.ArtistId);
        if (board!=null && (board.Id!=edit.BoardId || board.ConversationId!=edit.ConversationId))
            throw new ArgumentException("Reopen the saved storyboard.");
        if (board==null && (edit.Command!="save" || b.Commercials.Any(x=>x.Id==edit.BoardId)))
            throw new ArgumentException("Save the storyboard first.");
        board??=new(edit.BoardId,campaign,edit.ArtistId,edit.ConversationId,edit.Width,edit.Height,[]);
        var selected=new Dictionary<Guid,Guid>(board.Selected);
        if (board.Pending is { } request)
        {
            if (edit.RequestId!=request.RequestId || edit.Command is not ("accept" or "reject"))
                throw new ArgumentException("Review the outstanding commercial request first.");
            var status=await Progress(row,board,agents,ct);
            var accept=edit.Command=="accept";
            if (status.Status is "Sent" or "Queued" or "Running" or "Unavailable" || accept && status.AssetId==null)
                throw new ArgumentException("Wait for a verified video before approving or replacing it.");
            if (status.AssetId is Guid asset)
            {
                var version=board.History.Where(x=>x.ShotId==request.ShotId).Select(x=>x.Version).DefaultIfEmpty().Max()+1;
                var entry=new CommercialClip(request.RequestId,request.ShotId,asset,version,request.Parts,board.Width,board.Height,accept);
                board=board with { History=board.History.Prepend(entry).Take(60).ToArray() };
                if (accept && request.ShotId is Guid shot)
                {
                    selected[shot]=asset;
                    board=board with { Selected=selected,CurrentCut=null };
                }
                else if (accept) board=board with { ApprovedCut=asset,CurrentCut=asset };
            }
            board=board with { Pending=null,RequestedAt=null };
        }
        else if (edit.Command=="save")
        {
            if (edit.Scenes is not {Length:>=2 and <=4} scenes || scenes.Any(s=>s==null || s.Id==Guid.Empty ||
                string.IsNullOrWhiteSpace(s.Name) || s.Name.Length>40 || s.Script==null || s.Script.Length>300 ||
                s.Caption==null || s.Caption.Length>38 || s.Caption.Any(char.IsControl)) ||
                scenes.DistinctBy(s=>s.Id).Count()!=scenes.Length || scenes[^1].Motion!="still")
                throw new ArgumentException("Use two to four named shots. Keep the final product card still and captions under 39 characters.");
            foreach(var s in scenes)
                new CommercialBrief(board.Id,Guid.NewGuid(),s.Id,edit.Width,edit.Height,[s.Source()]).Validate();
            await CheckSources(row,board.ConversationId,scenes.Select(x=>x.PhotoId),false,ct);
            if (board.Width!=edit.Width || board.Height!=edit.Height) selected.Clear();
            foreach(var old in board.Scenes)
                if (!scenes.Any(s=>s.Id==old.Id && s.Source()==old.Source())) selected.Remove(old.Id);
            if (!board.Scenes.SequenceEqual(scenes) || board.Width!=edit.Width || board.Height!=edit.Height)
                board=board with { Scenes=scenes,Width=edit.Width,Height=edit.Height,Approved=false,Selected=selected,CurrentCut=null };
        }
        else if (edit.Command=="approve")
        {
            await CheckSources(row,board.ConversationId,board.Scenes.Select(x=>x.PhotoId),false,ct);
            board=board with { Approved=true };
        }
        else if (edit.Command=="prepare" && board.Approved)
        {
            if (b.Commercials.Any(x=>x.Pending!=null && x.ArtistId==board.ArtistId))
                throw new ArgumentException("Finish the artist's current commercial request before starting another.");
            var next=board.Request(edit.ShotId,Guid.NewGuid());
            await CheckSources(row,board.ConversationId,next.Parts.Select(p=>p.AssetId),edit.ShotId==null,ct);
            board=board with { Pending=next,RequestedAt=Now };
        }
        else throw new ArgumentException("Save and approve the storyboard before requesting a render.");
        b.Commercials.RemoveAll(x=>x.Id==board.Id);
        b.Commercials.Insert(0,board);
        return $"Commercial {board.Id:N} / {edit.Command} / {board.Pending?.RequestId ?? edit.RequestId}";
    }
}
