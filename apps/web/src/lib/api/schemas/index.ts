/**
 * API Schemas Index (FE-IMP-005)
 *
 * Centralized export for all Zod validation schemas
 */

// Auth schemas
export * from './auth.schemas';

// Games & Sessions schemas
export * from './games.schemas';

// Chat & Knowledge Base schemas
export * from './chat.schemas';

// «Le tue conversazioni» (#5367)
export * from './chat-conversations.schemas';

// PDF & Document Processing schemas
export * from './pdf.schemas';

// Document Collections schemas (Issue #2051)
export * from './documents.schemas';

// System Configuration schemas
export * from './config.schemas';

// Agent schemas (Issue #868)
export * from './agents.schemas';

// Streaming SSE schemas (Issue #1007)
export * from './streaming.schemas';

// Admin schemas (Issue #1679)
export * from './admin.schemas';

// Report schemas (Issue #920)
export * from './reports.schemas';

// Testing schemas (Issue #2139)
export * from './testing.schemas';

// ShareLinks schemas (Issue #2052)
export * from './share-links.schemas';

// Shared Game Catalog schemas (Issue #2372)
// BggGameDetailsSchema and BggGameDetails are re-exported from games.schemas in shared-games.schemas
// TypeScript handles the re-export correctly, so we can use export *
export * from './shared-games.schemas';

// User Library schemas
export * from './library.schemas';

// Share Requests schemas (Issue #2743)
export * from './share-requests.schemas';

// Admin Share Requests schemas (Issue #2745)
export * from './admin-share-requests.schemas';

// Game Contributors schemas (Issue #2746)
export * from './game-contributors.schemas';

// Agent Typologies schemas (Issue #AGT-012)
export * from './agent-typologies.schemas';

// AI Models Management schemas (Issue #2521)
export * from './ai-models.schemas';

// Agent profile admin page (#4169, ADR-095 6c)
export * from './agent-profile.schemas';

// Badge & Gamification schemas (Issue #2747)
export * from './badges.schemas';

// Rate Limit Configuration schemas (Issue #2750)
export * from './rate-limits.schemas';

// Session Quota schemas (Issue #3075)
export * from './session-quota.schemas';

// Email Verification schemas (Issue #3076)
export * from './email-verification.schemas';

// Chat Sessions schemas (Issue #3484)
export * from './chat-sessions.schemas';

// Tier-Strategy Configuration schemas (Issue #3440)
export * from './tier-strategy.schemas';

// AI Usage Tracking schemas (Issue #3338)
export * from './ai-usage.schemas';

// Knowledge Base Status schemas (Issue #4065)
export * from './knowledge-base.schemas';

// Chat Analytics schemas (Issue #3714)
export * from './chat-analytics.schemas';

// Model Performance schemas (Issue #3716)
export * from './model-performance.schemas';

// Admin Knowledge Base schemas (Issue #4784)
export * from './admin-knowledge-base.schemas';

// EntityLink schemas (Issue #5142 — Epic A EntityRelationships)
export * from './entity-link.schemas';

// Live Sessions schemas (Issue #5041 — Sessions Redesign)
export * from './live-sessions.schemas';

// Session Tracking schemas (Issue #5041 — Sessions Redesign)
export * from './session-tracking.schemas';

// AI Score Tracking schemas (Issue #121)

// LLM System Configuration schemas (Issue #5495)
export * from './llm-system-config.schemas';

// A/B Test schemas (Issue #5500)
export * from './ab-test.schemas';

// Game Nights schemas (Issue #33)
export * from './game-nights.schemas';

// Email Templates schemas (Issue #52-#56)
export * from './email-templates.schemas';

// Enhanced Save/Resume schemas (Issue #122)
export * from './save-resume.schemas';

// Invitation schemas (Issue #132)
export * from './invitation.schemas';

// Docker Container Management schemas (Issue #139)
export * from './docker.schemas';

// Tier & Usage schemas (Game Night Improvvisata — E2-4/E2-5)
export * from './tier.schemas';

// Session Invite schemas (Game Night Improvvisata)
export * from './session-invite.schemas';

// Ownership & RAG Access schemas
export * from './ownership.schemas';

// Agent Documents schemas (user-scoped document selection)
export * from './agent-documents.schemas';

// Indexer Versions schemas (Issue #1673)
export * from './indexer-versions.schemas';

// Contact form messages, admin list (#5266)
export * from './contact-messages.schemas';
