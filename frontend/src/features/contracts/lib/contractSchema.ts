import { z } from "zod";

import type { ContractRequest, ContractResponse } from "../api/contracts";

export const contractSchema = z
  .object({
    customerId: z.string({ error: "Chọn khách hàng" }).min(1, "Chọn khách hàng"),
    title: z.string().trim().min(1, "Nhập tiêu đề").max(255, "Tiêu đề tối đa 255 ký tự"),
    effectiveFrom: z.string({ error: "Chọn ngày bắt đầu" }).min(1, "Chọn ngày bắt đầu"),
    effectiveTo: z.string({ error: "Chọn ngày kết thúc" }).min(1, "Chọn ngày kết thúc"),
    amount: z
      .number({ error: "Nhập giá trị hợp đồng" })
      .min(0, "Giá trị hợp đồng phải từ 0 trở lên")
      .refine((value) => Math.abs(value * 100 - Math.round(value * 100)) < 1e-6, {
        message: "Tối đa 2 chữ số thập phân",
      }),
    currency: z
      .string()
      .refine(
        (value): boolean => value === "VND" || value === "USD",
        "Chọn VND hoặc USD",
      ),
    paymentDays: z
      .number({ error: "Nhập số ngày thanh toán" })
      .int("Số ngày là số nguyên")
      .min(0, "Thời hạn thanh toán từ 0 đến 365 ngày")
      .max(365, "Thời hạn thanh toán từ 0 đến 365 ngày"),
    paymentMethod: z.string().trim().min(1, "Chọn phương thức thanh toán"),
    paymentNote: z.string().optional(),
    serviceTerms: z.string().optional(),
    services: z.array(z.object({ serviceCode: z.string(), mandatory: z.boolean() })),
  })
  .refine((values) => values.effectiveFrom <= values.effectiveTo, {
    path: ["effectiveTo"],
    message: "Ngày kết thúc phải từ ngày bắt đầu trở đi",
  });

export type ContractFormValues = z.infer<typeof contractSchema>;

export const FIELD_MAP: Record<string, keyof ContractFormValues> = {
  customerId: "customerId",
  title: "title",
  effectiveFrom: "effectiveFrom",
  effectiveTo: "effectiveTo",
  "value.amount": "amount",
  "paymentTerms.paymentDays": "paymentDays",
  "paymentTerms.method": "paymentMethod",
  services: "services",
};

export function toValues(
  contract?: ContractResponse,
  presetCustomerId?: string,
): Partial<ContractFormValues> {
  if (!contract) {
    return {
      customerId: presetCustomerId,
      title: "",
      currency: "VND",
      paymentDays: 30,
      paymentMethod: "BANK_TRANSFER",
      paymentNote: "",
      serviceTerms: "",
      services: [],
    };
  }
  return {
    customerId: contract.customerId,
    title: contract.title,
    effectiveFrom: contract.effectiveFrom,
    effectiveTo: contract.effectiveTo,
    amount: Number(contract.value.amount),
    currency: contract.value.currency,
    paymentDays: contract.paymentTerms.paymentDays,
    paymentMethod: contract.paymentTerms.method,
    paymentNote: contract.paymentTerms.note ?? "",
    serviceTerms: contract.serviceTerms ?? "",
    services: contract.services.map((line) => ({
      serviceCode: line.serviceCode,
      mandatory: line.mandatory,
    })),
  };
}

export function toRequest(values: ContractFormValues): ContractRequest {
  return {
    customerId: values.customerId,
    title: values.title.trim(),
    effectiveFrom: values.effectiveFrom,
    effectiveTo: values.effectiveTo,
    value: { amount: values.amount, currency: values.currency },
    paymentTerms: {
      paymentDays: values.paymentDays,
      method: values.paymentMethod.trim(),
      note: values.paymentNote?.trim() || null,
    },
    serviceTerms: values.serviceTerms?.trim() || null,
    services: values.services,
  };
}
