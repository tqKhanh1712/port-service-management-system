# Workflow notification integration — open decisions

The four current Workflow events provide recipients directly: StepAssigned.AssigneeIds
and SubmitterId for DocumentApproved, DocumentRejected and RevisionRequested. ActorId
is not a recipient fallback. Empty recipient collections/IDs fail delivery rather than
invent recipients. Shared retains failed publications for its existing retry mechanism.

Current implementation choices for this task: types workflow.StepAssigned,
workflow.DocumentApproved, workflow.DocumentRejected, workflow.RevisionRequested;
fixed plain-text English status messages; internal /review/{escapedDocumentType}/{documentId}
links matching the current frontend review route. Summaries, amounts, customer names
and rejection/revision comments are not copied. Destination authorization remains
mandatory; this link grants no access.

F09-D02 remains open: no new active-user suppression or alternate-recipient policy
has been introduced. Product/F01 must decide treatment of deactivated/deleted payload
recipients. F09-D06/D07 remain open for localization, content policy, type governance
and link lifecycle; these minimal templates are implementation choices, not approval
of those broader policies. F09-D01/D03/D04/D05/D08 remain open and unchanged.

All recipients persist in one Shared transaction, joined to listener completion by
EventPublicationDispatcher. Separate handlers have stable distinct listener IDs.
Retries use Metadata.EventId, not publication ID; duplicates preserve original content
and read_at. No parallel inbox/outbox or broker consumers are introduced.
