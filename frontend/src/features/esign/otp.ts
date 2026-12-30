import axios from "axios";
import { http } from "@/shared/lib/http";

export const SIGNING_OTP_HEADER = "X-Signing-Otp-Challenge";

export interface OtpChallengeResponse {
  challengeId: string;
  maskedPhone: string;
  expiresAt: string;
  ttlSeconds: number;
  maxAttempts: number;
}

export interface OtpVerifyResponse {
  challengeId: string;
  verified: boolean;
  verifiedAt: string;
}

export interface SmsSimulatorItem {
  id: string;
  phoneNumber: string;
  recipientName: string;
  sender: string;
  body: string;
  documentType: string | null;
  documentId: string | null;
  createdAt: string;
}

export interface SmsDirectoryEntry {
  username: string;
  fullName: string;
  phoneNumber: string;
}

export interface SmsSimulatorInboxResponse {
  messages: SmsSimulatorItem[];
  directory: SmsDirectoryEntry[];
}

export function requestSigningOtp(
  documentType: string,
  documentId: string,
  documentNumber?: string,
): Promise<OtpChallengeResponse> {
  return http
    .post<OtpChallengeResponse>("/v1/signing-otp/request", {
      documentType,
      documentId,
      documentNumber,
    })
    .then((res) => res.data);
}

export function verifySigningOtp(challengeId: string, code: string): Promise<OtpVerifyResponse> {
  return http
    .post<OtpVerifyResponse>("/v1/signing-otp/verify", { challengeId, code })
    .then((res) => res.data);
}

/**
 * Dùng axios trực tiếp (không gắn interceptor bắt buộc login) để điện thoại mở /sms-inbox
 * trên cùng mạng Wi-Fi có thể đọc tin nhắn OTP mà không cần đăng nhập Keycloak.
 */
export function fetchSimulatorSmsInbox(phone?: string): Promise<SmsSimulatorInboxResponse> {
  const baseUrl = (import.meta.env.VITE_API_BASE_URL as string | undefined) ?? "/api";
  return axios
    .get<SmsSimulatorInboxResponse>(`${baseUrl}/v1/signing-otp/simulator-inbox`, {
      params: { phone: phone || undefined, limit: 40 },
    })
    .then((res) => res.data);
}
