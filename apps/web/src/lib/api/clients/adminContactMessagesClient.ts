/**
 * Admin Contact Messages API Client (#5266)
 *
 * The messages sent from `/contact`, for the admins. Read only: there is no action on a message,
 * and the backend deletes each one after 90 days.
 *
 * Endpoint: GET /api/v1/admin/contact-messages?page=&pageSize= (admin session).
 */

import {
  ContactMessageListResponseSchema,
  type ContactMessageListResponse,
} from '../schemas/contact-messages.schemas';

import type { HttpClient } from '../core/httpClient';

export interface GetContactMessagesParams {
  page?: number;
  pageSize?: number;
}

export interface AdminContactMessagesClient {
  /** One page of messages, newest first. */
  getMessages(params?: GetContactMessagesParams): Promise<ContactMessageListResponse>;
}

export function createAdminContactMessagesClient({
  httpClient,
}: {
  httpClient: HttpClient;
}): AdminContactMessagesClient {
  return {
    async getMessages(params) {
      const page = params?.page ?? 1;
      const pageSize = params?.pageSize ?? 20;
      const query = new URLSearchParams({ page: String(page), pageSize: String(pageSize) });

      const result = await httpClient.get(
        `/api/v1/admin/contact-messages?${query}`,
        ContactMessageListResponseSchema
      );

      // `get` answers null only on a 401 (the session expired): an empty page, not an error.
      return result ?? { items: [], totalCount: 0, page, pageSize };
    },
  };
}
