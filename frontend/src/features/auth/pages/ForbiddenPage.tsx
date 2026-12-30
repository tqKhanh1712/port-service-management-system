import { Button, Result } from "antd";
import { Link } from "react-router-dom";

export function ForbiddenPage() {
  return (
    <Result
      status="403"
      title="Không có quyền truy cập"
      subTitle="Bạn không có quyền truy cập trang này. Vui lòng liên hệ quản trị viên nếu cần được cấp quyền."
      extra={
        <Link to="/">
          <Button type="primary">Về Inbox</Button>
        </Link>
      }
    />
  );
}
