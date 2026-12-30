import { Button, Flex, Popover, Spin, Typography } from "antd";
import { QuestionCircleOutlined } from "@ant-design/icons";
import { useQuery } from "@tanstack/react-query";

import { fetchResolverPriority } from "../api/priceLists";
import { ScopeTag } from "./ScopeTag";

export function PriorityContent() {
  const priority = useQuery({
    queryKey: ["resolver-priority"],
    queryFn: fetchResolverPriority,
    staleTime: 300_000,
  });
  if (priority.isError)
    return <Typography.Text type="secondary">Chưa tải được thứ tự ưu tiên giá.</Typography.Text>;
  if (!priority.data) return <Spin size="small" />;
  return (
    <div style={{ maxWidth: 360 }}>
      <Flex vertical gap={4}>
        {priority.data.map((scope, index) => (
          <div key={scope} style={{ paddingInlineStart: index * 16 }}>
            {index + 1}. <ScopeTag scope={scope} />
          </div>
        ))}
      </Flex>
      <Typography.Paragraph type="secondary" style={{ margin: "8px 0 0" }}>
        Xét <b>theo từng dịch vụ</b>: nếu mức ưu tiên cao hơn không có dòng giá phù hợp thì hệ thống
        tìm ở mức tiếp theo theo thứ tự trên.
      </Typography.Paragraph>
    </div>
  );
}

export function PriorityExplainer() {
  return (
    <Popover title="Giá được chọn thế nào?" content={<PriorityContent />} trigger="click">
      <Button
        type="link"
        size="small"
        icon={<QuestionCircleOutlined />}
        style={{ paddingInline: 0 }}
      >
        Giá được chọn thế nào?
      </Button>
    </Popover>
  );
}
