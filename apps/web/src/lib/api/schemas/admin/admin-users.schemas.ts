/**
 * Admin User Management Schemas
 *
 * User CRUD, activity timeline, and sessions.
 */

import { z } from 'zod';

// ========== User Management ==========

export const AdminUserSchema = z.object({
  id: z.string().uuid(),
  email: z.string().email(),
  displayName: z.string(), // Allow empty display names from backend
  role: z.string().min(1),
  tier: z.string().optional().default('Free'), // Issue #3698: User tier
  createdAt: z.string(),
  lastSeenAt: z.string().nullable().optional(),
  isTwoFactorEnabled: z.boolean().optional(),
  isSuspended: z.boolean().optional().default(false),
  suspendReason: z.string().nullable().optional(),
});

export type AdminUser = z.infer<typeof AdminUserSchema>;

export const SuspendUserRequestSchema = z.object({
  reason: z.string().optional(),
});

export type SuspendUserRequest = z.infer<typeof SuspendUserRequestSchema>;

export const CreateUserRequestSchema = z.object({
  email: z.string().email(),
  password: z.string().min(12).max(128),
  displayName: z.string().min(1),
  role: z.string().min(1),
});

export type CreateUserRequest = z.infer<typeof CreateUserRequestSchema>;

export const UpdateUserRequestSchema = z.object({
  displayName: z.string().min(1).optional(),
  role: z.string().min(1).optional(),
});

export type UpdateUserRequest = z.infer<typeof UpdateUserRequestSchema>;

export const AdminUserResponseSchema = z.object({
  user: AdminUserSchema,
  message: z.string().optional(),
});

export type AdminUserResponse = z.infer<typeof AdminUserResponseSchema>;

export const DeleteUserResponseSchema = z.object({
  ok: z.boolean(),
  message: z.string(),
});

export type DeleteUserResponse = z.infer<typeof DeleteUserResponseSchema>;

// ========== User Activity Timeline (Issue #911) ==========

export const UserActivityDtoSchema = z.object({
  id: z.string().uuid(),
  action: z.string().min(1),
  resource: z.string().min(1),
  resourceId: z.string().nullable().optional(),
  result: z.string().min(1),
  details: z.string().nullable().optional(),
  createdAt: z.string().datetime({ offset: true }),
  ipAddress: z.string().nullable().optional(),
});

export type UserActivityDto = z.infer<typeof UserActivityDtoSchema>;

export const GetUserActivityResultSchema = z.object({
  activities: z.array(UserActivityDtoSchema),
  totalCount: z.number().int().min(0),
});

export type GetUserActivityResult = z.infer<typeof GetUserActivityResultSchema>;

export interface UserActivityFilters {
  actionFilter?: string;
  resourceFilter?: string;
  startDate?: Date;
  endDate?: Date;
  limit?: number;
}

// ========== Admin Sessions ==========

export const AdminSessionInfoSchema = z.object({
  id: z.string().uuid(),
  userId: z.string().uuid(),
  userEmail: z.string().email(),
  createdAt: z.string().datetime({ offset: true }),
  expiresAt: z.string().datetime({ offset: true }),
  lastSeenAt: z.string().datetime({ offset: true }).nullable().optional(),
  revokedAt: z.string().datetime({ offset: true }).nullable().optional(),
  ipAddress: z.string().nullable().optional(),
  userAgent: z.string().nullable().optional(),
});

export type AdminSessionInfo = z.infer<typeof AdminSessionInfoSchema>;

export interface GetAdminSessionsParams {
  limit?: number;
  userId?: string;
}
