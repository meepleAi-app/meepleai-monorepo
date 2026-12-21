import { z } from 'zod';

/**
 * Admin list of the contact form messages (#5266).
 *
 * `GET /api/v1/admin/contact-messages?page=&pageSize=`, newest first, read only.
 */

/**
 * `subject` is the key of the form's subject (`general`, `support`, …), not its label. It is a
 * plain string and not an enum on purpose: a key the backend accepts and this build does not know
 * yet must not hide the whole list from the admins. The page shows such a key as it is.
 */
export const ContactMessageDtoSchema = z.object({
  id: z.string().uuid(),
  name: z.string(),
  email: z.string(),
  subject: z.string(),
  message: z.string(),
  receivedAt: z.string().datetime({ offset: true }),
});

export type ContactMessageDto = z.infer<typeof ContactMessageDtoSchema>;

export const ContactMessageListResponseSchema = z.object({
  items: z.array(ContactMessageDtoSchema),
  totalCount: z.number().int().nonnegative(),
  page: z.number().int().positive(),
  pageSize: z.number().int().positive(),
});

export type ContactMessageListResponse = z.infer<typeof ContactMessageListResponseSchema>;
