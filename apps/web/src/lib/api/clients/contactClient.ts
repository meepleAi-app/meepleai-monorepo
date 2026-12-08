/**
 * Contact Form API Client
 *
 * Public endpoint for contact form submissions.
 * No authentication required.
 */

import { type HttpClient } from '../core/httpClient';

// ============================================================================
// Types
// ============================================================================

/**
 * The subjects the form offers, and the only ones the backend accepts (#5266): any other value is
 * refused by the validator. The label of each is `pages.contact.subjects.<key>`.
 */
export const CONTACT_SUBJECT_KEYS = [
  'general',
  'support',
  'feedback',
  'partnership',
  'press',
  'other',
] as const;

export type ContactSubjectKey = (typeof CONTACT_SUBJECT_KEYS)[number];

export function isContactSubjectKey(value: string): value is ContactSubjectKey {
  return (CONTACT_SUBJECT_KEYS as readonly string[]).includes(value);
}

export interface SendContactMessageRequest {
  name: string;
  email: string;
  subject: string;
  message: string;
  /**
   * Honeypot (#5266): a field hidden from people, so a person leaves it empty. When it is filled the
   * server still answers 200, but does not keep the message.
   */
  website?: string;
}

// ============================================================================
// Client Factory
// ============================================================================

export interface CreateContactClientParams {
  httpClient: HttpClient;
}

export function createContactClient({ httpClient }: CreateContactClientParams) {
  return {
    /**
     * Submit a contact form message
     * POST /api/v1/contact
     *
     * Public endpoint — no auth required. The message is kept for the admins
     * (`/admin/users/contact-messages`) and deleted after 90 days.
     *
     * @param data - Contact form data (name, email, subject key, message, honeypot)
     * @returns The message id (GUID string)
     */
    async send(data: SendContactMessageRequest): Promise<string> {
      return httpClient.post<string>('/api/v1/contact', data);
    },
  };
}

export type ContactClient = ReturnType<typeof createContactClient>;
