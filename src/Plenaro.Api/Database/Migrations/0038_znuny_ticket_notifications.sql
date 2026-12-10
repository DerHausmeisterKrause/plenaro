-- Separate notification inbox from the general article read/unread state.
-- No migration of old unread articles: the new policy starts without a flood.
CREATE TABLE znuny_ticket_notifications (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    user_id uuid NOT NULL REFERENCES "AspNetUsers"("Id") ON DELETE CASCADE,
    agent_id integer NOT NULL,
    ticket_id varchar(80) NOT NULL REFERENCES znuny_cached_tickets(ticket_id) ON DELETE CASCADE,
    kind varchar(16) NOT NULL CHECK(kind IN ('customer','note','assignment')),
    article_id varchar(80),
    created_at timestamptz NOT NULL DEFAULT now(),
    read_at timestamptz,
    CHECK((kind='assignment')=(article_id IS NULL))
);
CREATE UNIQUE INDEX ix_znuny_notification_article
    ON znuny_ticket_notifications(user_id,ticket_id,article_id) WHERE article_id IS NOT NULL;
CREATE INDEX ix_znuny_notification_inbox
    ON znuny_ticket_notifications(user_id,ticket_id) WHERE read_at IS NULL;

-- Central sync and confirmed personal assignment writes both update this
-- cache. Generate one event per newly acquired role, coalescing both roles
-- in the same update. Ordinary changed_at/state/booking updates do nothing.
CREATE FUNCTION plenaro_znuny_assignment_notifications() RETURNS trigger
LANGUAGE plpgsql AS $$
DECLARE
    previous_owner integer;
    previous_responsible integer;
BEGIN
    IF TG_OP='UPDATE' THEN
        previous_owner:=OLD.owner_agent_id;
        previous_responsible:=OLD.responsible_agent_id;
        IF NEW.owner_agent_id IS NOT DISTINCT FROM previous_owner AND
           NEW.responsible_agent_id IS NOT DISTINCT FROM previous_responsible THEN
            RETURN NEW;
        END IF;
        -- A notification must not reappear after loss of both roles.
        UPDATE znuny_ticket_notifications n SET read_at=now()
        WHERE n.ticket_id=NEW.ticket_id AND n.read_at IS NULL
          AND n.agent_id IS DISTINCT FROM NEW.owner_agent_id
          AND n.agent_id IS DISTINCT FROM NEW.responsible_agent_id;
    ELSE
        -- Initial/historical backfill is silent. New tickets discovered by
        -- normal delta sync can notify, but not old open-ticket imports.
        IF NEW.created_at IS NULL OR NOT EXISTS(
            SELECT 1 FROM znuny_sync_control c WHERE c.id=true
            AND c.bootstrap_finished_at IS NOT NULL AND c.delta_watermark IS NOT NULL
            AND NEW.created_at>=c.delta_watermark-interval '2 minutes'
        ) THEN RETURN NEW; END IF;
    END IF;
    IF lower(NEW.state_type)='closed' THEN RETURN NEW; END IF;
    INSERT INTO znuny_ticket_notifications(user_id,agent_id,ticket_id,kind)
    SELECT b.user_id,b.agent_id,NEW.ticket_id,'assignment'
    FROM znuny_approved_agent_bindings b
    WHERE (b.agent_id=NEW.owner_agent_id AND
           previous_owner IS DISTINCT FROM NEW.owner_agent_id)
       OR (b.agent_id=NEW.responsible_agent_id AND
           previous_responsible IS DISTINCT FROM NEW.responsible_agent_id);
    RETURN NEW;
END;
$$;
CREATE TRIGGER znuny_assignment_notifications
    AFTER INSERT OR UPDATE OF owner_agent_id,responsible_agent_id ON znuny_cached_tickets
    FOR EACH ROW EXECUTE FUNCTION plenaro_znuny_assignment_notifications();
