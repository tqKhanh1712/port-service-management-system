import axios from "axios";
import { useState } from "react";
import { App, Button, Tooltip } from "antd";
import { FilePdfOutlined } from "@ant-design/icons";

import { errorMessage } from "@/shared/lib/problem";
import type { ContractPdf } from "../api/pdf";

const REVOKE_AFTER_MS = 60_000;

interface Props {
  load: () => Promise<ContractPdf>;
}

export function PdfPreviewButton({ load }: Props) {
  const { message } = App.useApp();
  const [loading, setLoading] = useState(false);

  const open = async () => {
    const popup = window.open("", "_blank");
    if (popup) popup.opener = null;
    setLoading(true);
    try {
      const pdf = await load();
      const url = URL.createObjectURL(pdf.content);
      message.info(
        pdf.draft
          ? "Bản dự thảo – chưa dùng để ký."
          : "Bản chính đã được cố định theo revision được duyệt.",
      );
      if (popup) popup.location.href = url;
      else window.location.assign(url);
      window.setTimeout(() => URL.revokeObjectURL(url), REVOKE_AFTER_MS);
    } catch (error) {
      popup?.close();
      message.error(
        error instanceof Error && !axios.isAxiosError(error) ? error.message : errorMessage(error),
      );
    } finally {
      setLoading(false);
    }
  };

  return (
    <Tooltip title="Hồ sơ chưa duyệt: bản dự thảo. Hồ sơ đã duyệt: bản chính được lưu, kể cả sau khi hủy.">
      <Button icon={<FilePdfOutlined />} loading={loading} onClick={open}>
        Xem PDF
      </Button>
    </Tooltip>
  );
}
