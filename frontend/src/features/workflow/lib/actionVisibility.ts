import type { InstanceView } from "../api/workflow";

// Contract steps that return to the submitter use the explicit revision action in the UI.
// Preserve separate rejection for terminal steps and when the policy is unavailable.
export function showSeparateReject(instance: InstanceView): boolean {
  return !(
    instance.documentType === "CONTRACT" &&
    instance.steps.find((step) => step.state === "CURRENT")?.onReject === "BACK_TO_SUBMITTER"
  );
}
