# Notification read APIs

All routes require JWT authentication and derive recipient exclusively from
ICurrentUserProvider. No request body or recipient parameter is bound.

- GET /api/v1/notifications/unread-count: 200 `{ "count": 0 }`; counts all current
  user's rows where read_at IS NULL, independent of list pagination.
- PUT /api/v1/notifications/{id}/read: 204, including repeat requests; preserves
  first read_at. Missing or foreign-owned ID: identical 404 SYS_NOT_FOUND problem.
- PUT /api/v1/notifications/read-all: 204, including empty/repeated requests.

Read-all executes one recipient-scoped UPDATE of unread rows. At the normal
PostgreSQL READ COMMITTED isolation level its statement snapshot determines
eligibility. A notification committed before the snapshot is included; one not
visible to the snapshot remains unread, even if created_at is backdated. A repeated
read-all can include newly committed rows. Existing read_at values are untouched.
There is no created_at cutoff, table lock or promise that the count remains zero
once the statement finishes. Concurrent readers/writers use PostgreSQL row locking
and predicate rechecks; a concurrent first mark-read is not overwritten.

F09-D01 through D08 remain open in docs/decisions/F09-OPEN-DECISIONS.md in the
parent workspace. This API adds no FK, cleanup, replay, manual producer, content
policy or business deduplication. Inactive-user authentication follows existing
Identity enforcement; notification eligibility/reactivation policy is not defined
here. No mark-unread endpoint is included in SCRUM-422's requested routes.


## Realtime (one API instance)

NotificationCreated is externalized with Mandatory=true to portflow.events with
routing key notification.created. It contains Metadata (new EventId, system actor),
NotificationId and RecipientUserId only. Workflow EventId stays source_event_id.
Successful insert and publication share the listener transaction; duplicate insert
publishes nothing. Both worker/API register q.notification-realtime and its DLQ,
so Shared declares binding before publishing. Only API registers the consumer.
API profile keeps AutoStartup=false and selects just this queue via EnabledQueues;
worker profile retains existing jobs/consumers and never registers this consumer.
A jobs-enabled worker is required to recover incomplete outbox publications.

The authorized hub is /api/v1/notifications/hub. User mapping uses validated sub
as canonical UUID; query access_token is read only on the exact hub path for
WebSocket/SSE requests, with Authorization header taking precedence. Existing JWT
issuer/audience/signature/Identity validation is preserved. Connections close on
authentication expiry; inactive-account revocation during an open connection still
needs F01 policy. The hub has no methods for joining arbitrary recipients/groups.

SignalR payload is just {notificationId}; the browser invalidates its own query
prefix and reloads REST. It never treats push as authoritative unread count. Shared
inbox handles consumer dedup; a send followed by transaction failure may still
produce duplicate signals, which are harmless invalidations. No connected client
is a valid send result, not proof of browser receipt. Polling/reconnect recovers
misses. Read/read-all still refresh the local client; other tabs use polling.

Exactly one API instance is supported. A shared competing Rabbit queue cannot route
to sockets on other API replicas without a backplane/equivalent fan-out. No Redis
or scale-out support is included. Do not deploy multiple API replicas for realtime.

Production requires HTTPS and WebSocket reverse-proxy support. API profile suppresses
Hosting.Diagnostics request logs to avoid query JWT logging; proxies/ingress/tracing
must also redact access_token. Apply the same logging protection if using dev/test
profiles outside isolated tests. No tokens should be logged by custom middleware.
