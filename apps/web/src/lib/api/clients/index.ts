/**
 * API Clients Index (FE-IMP-005)
 *
 * Centralized export for all feature clients
 */

export * from './authClient';
export * from './gamesClient';
export * from './sessionsClient';
export * from './chatClient';
export * from './pdfClient';
export * from './configClient';
export * from './bggClient';
export * from './agentsClient';
export * from './adminClient';
export * from './alerts';
export * from './documentsClient';
export * from './shareLinksClient'; // ISSUE-2052
export * from './notifications'; // ISSUE-2053
export * from './sharedGamesClient'; // ISSUE-2372
export * from './libraryClient'; // User library
export * from './shareRequestsClient'; // ISSUE-2743
export * from './adminShareRequestsClient'; // ISSUE-2745
export * from './gameContributorsClient'; // ISSUE-2746
export * from './badgesClient'; // ISSUE-2747
export * from './rateLimitsClient'; // ISSUE-2750
export * from './emailVerificationClient'; // ISSUE-3076
export * from './chatSessionsClient'; // ISSUE-3484
export * from './testResultsClient'; // ISSUE-3379
export * from './tierStrategyClient'; // ISSUE-3440
export * from './dashboardClient'; // ISSUE-3316, ISSUE-3319
export * from './knowledgeBaseClient'; // ISSUE-4065
export * from './ragExecutionClient'; // ISSUE-4459
export * from './entityLinksClient'; // ISSUE-5129
export * from './liveSessionsClient'; // ISSUE-5041 — Sessions Redesign
export * from './sessionTrackingClient'; // ISSUE-5041 — Sessions Redesign
export * from './gameToolkitClient'; // AI Toolkit Generation
export * from './toolboxClient'; // Epic #412: Game Toolbox
export * from './sessionStatisticsClient'; // P4: Session Analytics
export * from './gameNightsClient'; // Issue #33 — Game Nights
export * from './invitationsClient'; // Issue #132 — User Invitations
export * from './gameNightBggClient'; // Game Night Improvvisata
export * from './tierClient'; // Game Night Improvvisata — Tier & Usage
export * from './sessionInviteClient'; // Game Night Improvvisata — Session Invites
export * from './wishlistClient'; // Wishlist
export * from './playRecordsClient'; // Play Records
export * from './featureFlagsClient'; // User Feature Flags
export * from './sandboxClient'; // RAG Sandbox Dashboard
export * from './onboardingClient'; // First-time user onboarding
export * from './accessRequestsClient'; // Invite-only registration
export * from './stagingAllowlistClient'; // #845 DevOps Wave 1
export * from './adminNotificationsClient'; // Admin manual notifications
export * from './contactClient'; // Public contact form
export * from './adminContactMessagesClient'; // #5266 — admin list of the contact form messages
export * from './agentMemoryClient'; // AgentMemory — groups, game memory
export * from './agentDocumentsClient'; // User-scoped agent document selection
export * from './infrastructureClient'; // AI Infrastructure Dashboard
export * from './kbDocsClient'; // Issue #1592 Phase 2b — cross-game per-user KB docs listing
export * from './kbQualityClient'; // Issue #1675 — Per-doc KB quality evaluations
export * from './activityClient'; // Issue #1593 Phase 3b — cross-entity activity feed
export * from './toolkit'; // Default Game Toolkit — session events & dice presets
export * from './sessionSnapshotsClient'; // Session Vision AI — snapshot CRUD
export * from './agentSessionsClient'; // Issue #3375 — session-based agent lifecycle (launch/config/end)
export * from '../session-flow'; // Session Flow v2.1 — typed client + DTOs
