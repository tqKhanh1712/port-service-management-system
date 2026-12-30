import { Button, Flex } from "antd";

import { showSeparateReject } from "@/features/workflow/lib/actionVisibility";

import type { ApprovalActionType, InstanceView } from "@/features/workflow";

export function MobileActionBar({
  instance,
  onAction,
}: {
  instance: InstanceView;
  onAction(action: ApprovalActionType): void;
}) {
  return (
    <div className="pf-sticky-footer" role="toolbar" aria-label="Thao tác duyệt">
      <Flex gap={8}>
        {showSeparateReject(instance) && (
          <Button danger block onClick={() => onAction("REJECT")}>
            Từ chối
          </Button>
        )}
        <Button block onClick={() => onAction("REQUEST_REVISION")}>
          Y/c sửa
        </Button>
        <Button type="primary" block onClick={() => onAction("APPROVE")}>
          Duyệt
        </Button>
      </Flex>
    </div>
  );
}
