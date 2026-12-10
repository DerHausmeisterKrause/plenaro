using Npgsql;
using Plenaro.Api.Znuny;

internal static class TicketNotificationDatabaseTest
{
    public static async Task RunAsync(string connectionString)
    {
        const string schema="ci_znuny_notifications";
        var builder=new NpgsqlConnectionStringBuilder(connectionString){SearchPath=schema,Pooling=false};
        await using var root=new NpgsqlConnection(connectionString);
        await root.OpenAsync();
        async Task Execute(NpgsqlConnection db,string sql){
            await using var cmd=new NpgsqlCommand(sql,db);
            await cmd.ExecuteNonQueryAsync();
        }
        await Execute(root,"CREATE SCHEMA "+schema);
        try{
            await using var db=new NpgsqlConnection(builder.ConnectionString);
            await db.OpenAsync();
            await Execute(db,"""
                CREATE TABLE "AspNetUsers"("Id" uuid PRIMARY KEY);
                CREATE TABLE znuny_cached_tickets(ticket_id varchar(80) PRIMARY KEY,
                    owner_agent_id integer,responsible_agent_id integer,state_type text NOT NULL,
                    created_at timestamptz,changed_at timestamptz);
                CREATE TABLE znuny_approved_agent_bindings(user_id uuid PRIMARY KEY,agent_id integer NOT NULL);
                CREATE TABLE znuny_sync_control(id boolean PRIMARY KEY,bootstrap_finished_at timestamptz,
                    delta_watermark timestamptz);
                INSERT INTO "AspNetUsers" VALUES
                  ('00000000-0000-0000-0000-000000000077'),
                  ('00000000-0000-0000-0000-000000000088'),
                  ('00000000-0000-0000-0000-000000000099');
                INSERT INTO znuny_approved_agent_bindings VALUES
                  ('00000000-0000-0000-0000-000000000077',77),
                  ('00000000-0000-0000-0000-000000000088',88),
                  ('00000000-0000-0000-0000-000000000099',99);
                INSERT INTO znuny_sync_control VALUES(true,now(),now()-interval '10 minutes');
                INSERT INTO znuny_cached_tickets VALUES('77',77,88,'open',now()-interval '1 day',now());
                """);
            foreach(var migration in new[]{"0032_znuny_article_read_state.sql","0038_znuny_ticket_notifications.sql"})
                await Execute(db,await File.ReadAllTextAsync("src/Plenaro.Api/Database/Migrations/"+migration));
            var user77=Guid.Parse("00000000-0000-0000-0000-000000000077");
            var user88=Guid.Parse("00000000-0000-0000-0000-000000000088");
            var user99=Guid.Parse("00000000-0000-0000-0000-000000000099");
            ZnunyReader.Article Article(string id,string sender,string channel,int creator,decimal minutes=0)=>
                new(id,"Test","Test","","","",sender,channel,"2026-12-10 09:00:00","text/plain",
                    Array.Empty<ZnunyReader.Attachment>(),creator,minutes);
            async Task<long> Count(string filter="true"){
                await using var cmd=new NpgsqlCommand("SELECT count(*) FROM znuny_ticket_notifications WHERE "+filter,db);
                return Convert.ToInt64(await cmd.ExecuteScalarAsync());
            }
            var baseline=Article("100","customer","Email",1);
            await ZnunyArticleReadTracker.ObserveAsync(db,"77",new[]{baseline},user99,CancellationToken.None);
            Check(await Count()==0,"first snapshot and migration are silent");
            var articles=new[]{baseline,Article("101","agent","Internal",77),
                Article("102","customer","Email",1),Article("103","agent","Email",88),
                Article("104","agent","Internal",99,15),Article("105","system","Internal",1)};
            await ZnunyArticleReadTracker.ObserveAsync(db,"77",articles,null,CancellationToken.None);
            Check(await Count("kind='note' AND agent_id=88 AND article_id='101'")==1 &&
                await Count("kind='customer' AND article_id='102'")==2 &&
                await Count()==3,"owner/responsible only; no own notes, outgoing mail, booking or system event");
            await ZnunyArticleReadTracker.ObserveAsync(db,"77",articles,null,CancellationToken.None);
            Check(await Count()==3,"repeated snapshots are idempotent");
            Check((await ZnunyArticleReadTracker.UnreadIdsAsync(db,user77,"77",CancellationToken.None)).Contains("102"),
                "customer event is readable even without a previous personal watcher");
            await ZnunyArticleReadTracker.MarkReadAsync(db,user88,"77","101",CancellationToken.None);
            Check(await Count("agent_id=88 AND article_id='101' AND read_at IS NULL")==0,"read acknowledges only matching event");
            await Execute(db,"UPDATE znuny_cached_tickets SET changed_at=now(),state_type='closed' WHERE ticket_id='77'");
            Check(await Count()==3,"closing alone does not generate an event");
            await Execute(db,"UPDATE znuny_cached_tickets SET state_type='open',owner_agent_id=99,responsible_agent_id=99 WHERE ticket_id='77'");
            Check(await Count("kind='assignment' AND agent_id=99")==1 &&
                await Count("agent_id IN (77,88) AND read_at IS NULL")==0,
                "assignment coalesces roles and retires notifications of former assignees");
            await Execute(db,"UPDATE znuny_cached_tickets SET owner_agent_id=99 WHERE ticket_id='77'");
            Check(await Count("kind='assignment'")==1,"same assignment does not repeat");
            await Execute(db,"UPDATE znuny_cached_tickets SET responsible_agent_id=88 WHERE ticket_id='77'");
            Check(await Count("kind='assignment' AND agent_id=88")==1,"responsible assignment notified");
            await Execute(db,"INSERT INTO znuny_cached_tickets VALUES('old',77,NULL,'open',now()-interval '2 days',now()),('new',77,NULL,'open',now(),now())");
            Check(await Count("ticket_id='old'")==0&&await Count("ticket_id='new' AND kind='assignment'")==1,
                "historical cache imports silent; newly created assigned tickets notify");
            Console.WriteLine("PASS: PostgreSQL ticket notification regression tests.");
        }finally{await Execute(root,"DROP SCHEMA "+schema+" CASCADE");}
    }
    private static void Check(bool value,string label){
        if(!value)throw new Exception("FAILED: "+label);
    }
}
