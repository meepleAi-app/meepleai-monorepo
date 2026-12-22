/**
 * Email Verification Client (Issue #3076)
 *
 * Modular client for Email Verification operations.
 * Backend endpoints from Issue #3071.
 */

import {
  VerifyEmailResponseSchema,
  ResendVerificationResponseSchema,
  EmailChangeLinkResponseSchema,
  type VerifyEmailResponse,
  type ResendVerificationResponse,
  type EmailChangeLinkResponse,
} from '../schemas';

import type { HttpClient } from '../core/httpClient';

export interface CreateEmailVerificationClientParams {
  httpClient: HttpClient;
}

/**
 * Email Verification API client with Zod validation
 */
export function createEmailVerificationClient({ httpClient }: CreateEmailVerificationClientParams) {
  return {
    /**
     * Verify email with token
     * POST /api/v1/auth/email/verify
     *
     * @param token - The verification token from the email link
     * @returns VerifyEmailResponse with ok status and message
     * @throws ApiError if token is invalid, expired, or already used
     */
    async verifyEmail(token: string): Promise<VerifyEmailResponse> {
      return httpClient.post('/api/v1/auth/email/verify', { token }, VerifyEmailResponseSchema);
    },

    /**
     * Resend verification email
     * POST /api/v1/auth/email/resend
     *
     * Rate limited to 1 request per minute.
     *
     * @param email - The email address to resend verification to
     * @returns ResendVerificationResponse with ok status and message
     * @throws ApiError if rate limited (429) or other server error
     */
    async resendVerificationEmail(email: string): Promise<ResendVerificationResponse> {
      return httpClient.post(
        '/api/v1/auth/email/resend',
        { email },
        ResendVerificationResponseSchema
      );
    },

    /**
     * Confirm an email change with the token sent to the new address (#5449)
     * POST /api/v1/auth/email/change/confirm
     *
     * @throws ApiError with code `email_change_link_invalid` (400) or `email_taken` (409)
     */
    async confirmEmailChange(token: string): Promise<EmailChangeLinkResponse> {
      return httpClient.post(
        '/api/v1/auth/email/change/confirm',
        { token },
        EmailChangeLinkResponseSchema
      );
    },

    /**
     * Follow the link of the notice of an email change (#5449): it stops the change while it waits, and within 7 days
     * of the confirmation it brings the account back (`reverted: true`).
     * POST /api/v1/auth/email/change/cancel
     *
     * @throws ApiError with code `email_change_link_invalid` (400), or `email_change_account_moved`,
     * `email_change_revert_expired`, `email_change_old_address_taken`, `concurrent_edit` (409)
     */
    async cancelEmailChange(token: string): Promise<EmailChangeLinkResponse> {
      return httpClient.post(
        '/api/v1/auth/email/change/cancel',
        { token },
        EmailChangeLinkResponseSchema
      );
    },
  };
}

export type EmailVerificationClient = ReturnType<typeof createEmailVerificationClient>;
