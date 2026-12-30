import { z } from "zod";
export const TAX_CODE_PATTERN = /^[0-9]{10}(-[0-9]{3})?$/;
export const PHONE_PATTERN = /^\+?[0-9][0-9 ()-]{5,29}[0-9]$/;
export const MIN_SUSPEND_REASON = 10;
export const normalizeTaxCode = (raw: string | null | undefined) =>
  (raw ?? "").replace(/[\s.]/g, "");
export const isValidTaxCode = (raw: string | null | undefined) =>
  TAX_CODE_PATTERN.test(normalizeTaxCode(raw));
export const isValidPhone = (raw: string | null | undefined) => {
  const value = raw?.trim();
  if (!value) return true;
  const digits = value.replace(/[^0-9]/g, "").length;
  return value.length <= 32 && PHONE_PATTERN.test(value) && digits >= 7 && digits <= 15;
};
const optionalText = (max: number) =>
  z
    .string()
    .trim()
    .max(max, `Tối đa ${max} ký tự`)
    .optional()
    .nullable()
    .transform((value) => value || null);
export const contactSchema = z.object({
  name: optionalText(200),
  email: optionalText(254).refine(
    (value) => !value || z.email().safeParse(value).success,
    "Email không hợp lệ",
  ),
  phone: optionalText(32).refine(
    isValidPhone,
    "Số điện thoại phải có 7–15 chữ số, chỉ cho phép +, khoảng trắng, ngoặc và gạch nối",
  ),
  role: optionalText(200),
  primary: z.boolean().default(false),
});
export const customerSchema = z
  .object({
    name: z.string().trim().min(1, "Vui lòng nhập tên khách hàng").max(500, "Tối đa 500 ký tự"),
    taxCode: z.string().optional(),
    address: optionalText(2000),
    representative: z
      .object({ fullName: optionalText(200), position: optionalText(200) })
      .optional()
      .nullable(),
    contacts: z.array(contactSchema).max(100, "Tối đa 100 người liên hệ").default([]),
  })
  .refine((value) => !value.contacts.length || value.contacts.some((c) => c.primary), {
    message: "Chọn ít nhất một liên hệ chính",
    path: ["contacts"],
  });
export type CustomerFormValues = z.input<typeof customerSchema>;
export type CustomerFormOutput = z.output<typeof customerSchema>;
