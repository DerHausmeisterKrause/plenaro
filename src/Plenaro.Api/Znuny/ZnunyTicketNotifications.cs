using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Npgsql;
using NpgsqlTypes;
using Plenaro.Api.Identity;

namespace Plenaro.Api.Znuny;

public static class ZnunyTicketNotifications
{
    // Use authoritative sender/channel/creator fields, never display names or
    // email matching. Unknown agent authors fail closed. Standard Znuny
    // TicketGet returns TimeUnit; nonzero notes with accounting are suppressed.
    public static string? ArticleKind(ZnunyReader.Article article,int agentId,bool closed)
    {
        if(article.SenderType.Equals("customer",StringComparison.OrdinalIgnoreCase))
            return "customer";
        if(closed||!article.SenderType.Equals("agent",StringComparison.OrdinalIgnoreCase)||
           article.CreatorAgentId is not int creator||creator<=0||creator==agentId)
            return null;
        if(article.AccountedMinutes is {} minutes&&minutes!=0||
           article.Subject.Equals("TaskTool Zeitbuchung",StringComparison.OrdinalIgnoreCase))
            return null;
        return article.Channel.Trim().ToLowerInvariant() is
            "internal" or "note" or "note-internal" or "note-external"?"note":null;
    }

    internal static async Task ObserveArticleAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        string ticketId,ZnunyReader.Article article,CancellationToken ct)
    {
        var recipients=new List<(Guid User,int Agent,bool Closed)>();
        await using(var query=new NpgsqlCommand("""
            SELECT b.user_id,b.agent_id,lower(t.state_type)='closed'
            FROM znuny_cached_tickets t
            JOIN znuny_approved_agent_bindings b
              ON b.agent_id=t.owner_agent_id OR b.agent_id=t.responsible_agent_id
            WHERE t.ticket_id=@ticket
            """,db,tx)){
            query.Parameters.AddWithValue("ticket",ticketId);
            await using var rows=await query.ExecuteReaderAsync(ct);
            while(await rows.ReadAsync(ct))recipients.Add((rows.GetGuid(0),rows.GetInt32(1),rows.GetBoolean(2)));
        }
        foreach(var recipient in recipients){
            if(ArticleKind(article,recipient.Agent,recipient.Closed) is not {} kind)continue;
            // Do not reopen an article the user has already read. Also seed
            // normal read state for assigned users who never opened the list.
            await using var insert=new NpgsqlCommand("""
                WITH added AS (
                    INSERT INTO znuny_ticket_notifications(user_id,agent_id,ticket_id,kind,article_id)
                    SELECT @user,@agent,@ticket,@kind,@article
                    WHERE NOT EXISTS(SELECT 1 FROM znuny_ticket_article_read_state
                        WHERE user_id=@user AND ticket_id=@ticket AND article_id=@article AND read_at IS NOT NULL)
                    ON CONFLICT DO NOTHING RETURNING user_id,ticket_id,article_id
                )
                INSERT INTO znuny_ticket_article_read_state(user_id,ticket_id,article_id)
                SELECT user_id,ticket_id,article_id FROM added
                ON CONFLICT DO NOTHING
                """,db,tx);
            insert.Parameters.AddWithValue("user",recipient.User);
            insert.Parameters.AddWithValue("agent",recipient.Agent);
            insert.Parameters.AddWithValue("ticket",ticketId);
            insert.Parameters.AddWithValue("kind",kind);
            insert.Parameters.AddWithValue("article",article.Id);
            await insert.ExecuteNonQueryAsync(ct);
        }
    }

    public sealed record AssignmentRead(string TicketId,string[]? Ids);

    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/ticket-notifications",async(HttpContext http,
            UserManager<ApplicationUser> users,IConfiguration config,CancellationToken ct)=>{
            var user=await users.GetUserAsync(http.User);
            if(user is null||user.IsDisabled)return Results.Unauthorized();
            http.Response.Headers.CacheControl="no-store";
            await using var db=new NpgsqlConnection(config.GetConnectionString("Plenaro"));
            await db.OpenAsync(ct);
            // Strictly local: never probe candidate queues or contact Znuny.
            // Recheck the approved binding and ownership on EVERY poll.
            await using var cmd=new NpgsqlCommand("""
                SELECT t.ticket_id,t.ticket_number,t.title,
                    COALESCE(array_agg(n.article_id ORDER BY n.id)
                        FILTER(WHERE n.article_id IS NOT NULL),ARRAY[]::varchar[]),
                    COALESCE(array_agg(n.id::text ORDER BY n.id)
                        FILTER(WHERE n.kind='assignment'),ARRAY[]::text[]),
                    array_agg(DISTINCT n.kind)
                FROM znuny_ticket_notifications n
                JOIN znuny_cached_tickets t ON t.ticket_id=n.ticket_id
                JOIN znuny_approved_agent_bindings b
                    ON b.user_id=n.user_id AND b.agent_id=n.agent_id
                WHERE n.user_id=@user AND n.read_at IS NULL
                  AND (b.agent_id=t.owner_agent_id OR b.agent_id=t.responsible_agent_id)
                GROUP BY t.ticket_id,t.ticket_number,t.title
                ORDER BY max(n.created_at) DESC,t.ticket_id
                """,db);
            cmd.Parameters.AddWithValue("user",user.Id);
            var result=new List<object>();
            await using var rows=await cmd.ExecuteReaderAsync(ct);
            while(await rows.ReadAsync(ct)){
                var articleIds=rows.GetFieldValue<string[]>(3);
                result.Add(new{ticketId=rows.GetString(0),ticketNumber=rows.GetString(1),
                    title=rows.GetString(2),unreadArticleIds=articleIds,unreadArticleCount=articleIds.Length,
                    assignmentIds=rows.GetFieldValue<string[]>(4),notificationKinds=rows.GetFieldValue<string[]>(5)});
            }
            return Results.Ok(result);
        });
        group.MapPost("/ticket-notifications/read-assignment",async(AssignmentRead input,HttpContext http,
            UserManager<ApplicationUser> users,IConfiguration config,IAntiforgery anti,CancellationToken ct)=>{
            if(!await anti.IsRequestValidAsync(http))return Results.BadRequest();
            var user=await users.GetUserAsync(http.User);
            if(user is null||user.IsDisabled)return Results.Unauthorized();
            if(string.IsNullOrWhiteSpace(input.TicketId)||input.TicketId.Length>80||
               input.Ids is not {Length:>0 and <=500}||
               input.Ids.Any(id=>!long.TryParse(id,out var parsed)||parsed<=0))
                return Results.BadRequest();
            await using var db=new NpgsqlConnection(config.GetConnectionString("Plenaro"));
            await db.OpenAsync(ct);
            await using var cmd=new NpgsqlCommand("""
                UPDATE znuny_ticket_notifications n SET read_at=now()
                FROM znuny_cached_tickets t,znuny_approved_agent_bindings b
                WHERE n.user_id=@user AND n.kind='assignment' AND n.read_at IS NULL
                  AND n.ticket_id=@ticket AND n.id=ANY(@ids)
                  AND t.ticket_id=n.ticket_id AND b.user_id=n.user_id AND b.agent_id=n.agent_id
                  AND (b.agent_id=t.owner_agent_id OR b.agent_id=t.responsible_agent_id)
                """,db);
            cmd.Parameters.AddWithValue("user",user.Id);
            cmd.Parameters.AddWithValue("ticket",input.TicketId);
            cmd.Parameters.Add("ids",NpgsqlDbType.Array|NpgsqlDbType.Bigint).Value=input.Ids.Select(long.Parse).ToArray();
            await cmd.ExecuteNonQueryAsync(ct);
            return Results.NoContent();
        });
    }
}
