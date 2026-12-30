import type { AddendumAction, AddendumResponse } from "../api/addenda";

export function addendumActions(addendum: AddendumResponse): AddendumAction[] {
  // Status alone cannot establish scope, configuration or parent eligibility.
  return addendum.allowedActions ?? [];
}
