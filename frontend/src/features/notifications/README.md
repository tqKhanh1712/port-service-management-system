# Notification bell

Uses authenticated SessionProvider identity in query keys and the existing HTTP
client for JWT renewal/session errors. Mounted only inside the authenticated app.
List and unread count refresh every 60 seconds (list only while open), on opening,
on window focus and after successful mutations. UI pagination is 1-based; API is
0-based. Read state comes solely from readAt. No optimistic unread-count guesses.

Backend fields: items/total/page/size; item id/type/title/body/link/createdAt/readAt;
count response {count}; PUT read/read-all return 204.

Current backend Workflow links match /review/:documentType/:documentId. Only that
route with a UUID document ID is enabled here. Null, malformed, external and unknown
links show a non-clickable fallback. Existence/permission remain the destination's
responsibility. No evidence of other link producers yet; extend allowlist with router
verification when those producers are added. Types containing encoded slashes are
not navigable in this UI; current Workflow document types use simple identifiers.

F09-D02, D06/D07 and other existing open decisions remain unresolved: inactive-user
policy, localization/content and broader link governance are not approved here.
Server text is rendered as plain React text, never HTML. SignalR now adds refresh hints; polling is retained.


Realtime uses the official @microsoft/signalr client at the configured API base plus
/v1/notifications/hub. Existing OIDC accessToken/renewToken supply credentials; logs
are disabled. Connect/reconnect and NotificationCreated invalidate user-scoped query
keys. Initial start failure and exhausted reconnect schedule a separate 5s retry;
cleanup cancels retry and stops connection on unmount/user change. Vite proxies
WebSocket upgrades. One API instance only; realtime does not guarantee receipt.
