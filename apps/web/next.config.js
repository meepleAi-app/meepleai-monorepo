/** @type {import('next').NextConfig} */

// Issue #1817: DOMMatrix polyfill for pdfjs-dist SSR compatibility
// Must be loaded BEFORE any bundler operations
if (typeof window === 'undefined' && typeof global !== 'undefined') {
  global.DOMMatrix = class DOMMatrix {
    constructor(init) {
      this.m11 = 1;
      this.m12 = 0;
      this.m13 = 0;
      this.m14 = 0;
      this.m21 = 0;
      this.m22 = 1;
      this.m23 = 0;
      this.m24 = 0;
      this.m31 = 0;
      this.m32 = 0;
      this.m33 = 1;
      this.m34 = 0;
      this.m41 = 0;
      this.m42 = 0;
      this.m43 = 0;
      this.m44 = 1;
      this.a = 1;
      this.b = 0;
      this.c = 0;
      this.d = 1;
      this.e = 0;
      this.f = 0;
      this.is2D = true;
      this.isIdentity = true;

      if (Array.isArray(init) && init.length === 16) {
        [
          this.m11,
          this.m12,
          this.m13,
          this.m14,
          this.m21,
          this.m22,
          this.m23,
          this.m24,
          this.m31,
          this.m32,
          this.m33,
          this.m34,
          this.m41,
          this.m42,
          this.m43,
          this.m44,
        ] = init;
      }
    }

    translate() {
      return this;
    }
    scale() {
      return this;
    }
    rotate() {
      return this;
    }
    multiply() {
      return this;
    }
    toString() {
      return '[object DOMMatrix]';
    }
  };

  console.log('[Polyfill] DOMMatrix polyfill loaded in next.config.js');
}

/**
 * Next.js Configuration
 *
 * Issue #1077: App Router Migration (COMPLETE ✅)
 * -----------------------------------------------
 * This project has been fully migrated to App Router.
 *
 * Migration Complete:
 * - All 31 pages migrated to App Router (app/ directory)
 * - Pages Router removed (except pages/api/ for API routes)
 * - Legacy files removed: _app.tsx, _document.tsx, all page components
 *
 * Benefits Realized:
 * - ~10% reduced JavaScript bundle size via Server Components
 * - Improved performance and SEO
 * - Modern React features (Server Components, Suspense, Streaming)
 * - Better code organization with colocation
 *
 * Issue #994: Frontend Build Optimization (BGAI-054)
 * --------------------------------------------------
 * Build optimizations applied:
 * - Bundle inspection: `pnpm bundle:analyze` (`next analyze`, Turbopack). The
 *   webpack @next/bundle-analyzer wrapper is gone (#5414): under Turbopack it
 *   produced no report.
 * - optimizePackageImports for tree-shaking heavy libraries
 * - Lazy loading for Monaco Editor (PromptEditor)
 *
 * Issue #1817: DOM API Polyfills for pdfjs-dist SSR
 * -------------------------------------------------
 * - instrumentation.ts provides DOMMatrix polyfill for Node.js SSR
 * - Enables pdfjs-dist to work during Next.js static generation
 *
 * Directory Structure:
 * - app/: All application pages and layouts (App Router)
 * - pages/api/: API routes only (standard Next.js practice)
 *
 * @see https://nextjs.org/docs/app/building-your-application/routing
 */

const nextConfig = {
  reactStrictMode: true,
  output: 'standalone', // Enable Docker-optimized output
  // Off to prevent ERR_CONTENT_DECODING_FAILED in proxy: compression is left to the edge in front of the app
  // (Cloudflare Tunnel in staging and production). #4978: Lighthouse CI has no edge in front of `next start`,
  // so it turns compression on with NEXT_COMPRESS=true, which `next start` reads when it starts.
  compress: process.env.NEXT_COMPRESS === 'true',

  // Issue #2209: Next.js Image optimization — configure remote image domains.
  //
  // Issue #2123 — BGG ToS compliance:
  //   - Removed `cf.geekdo-images.com` and `**.boardgamegeek.com` from the
  //     allowlist. ADR-059 §5 bans user-side BGG asset traffic.
  //   - Removed the catch-all `{ hostname: '**' }`. Without it, every new
  //     legitimate hostname requires an explicit PR review — this is the
  //     true fail-closed posture the previous allowlist only pretended to
  //     have.
  //
  // To add a new image host: append an entry below + justify in PR description.
  // Adding `geekdo` or `boardgamegeek` is blocked by the `pnpm lint:bgg` CI gate
  // and by the ESLint custom rule `local/no-bgg-host`.
  images: {
    // Issue #2123 — custom loader runtime guard. Redirects any BGG-host src to
    // the static placeholder + fires a beacon to /api/metrics/bgg-attempt so
    // ops can observe the (must-be-zero) `meepleai_bgg_url_attempted_render_total`
    // counter. See src/lib/images/safe-loader.ts for the implementation rationale.
    loader: 'custom',
    loaderFile: './src/lib/images/safe-loader.ts',
    remotePatterns: [
      // Storybook + dev placeholder service
      { protocol: 'https', hostname: 'picsum.photos', pathname: '/**' },
      { protocol: 'https', hostname: 'placehold.co', pathname: '/**' },
      // Cloudflare R2 — production cover assets (covers/{gameId}/cover.webp)
      { protocol: 'https', hostname: '**.r2.cloudflarestorage.com', pathname: '/**' },
      { protocol: 'https', hostname: '*.r2.dev', pathname: '/**' },
      // Wikimedia Commons — attribution back-link target + canonical asset host
      { protocol: 'https', hostname: 'commons.wikimedia.org', pathname: '/**' },
      { protocol: 'https', hostname: 'upload.wikimedia.org', pathname: '/**' },
      // Self-hosted assets on the production domain
      { protocol: 'https', hostname: 'meepleai.app', pathname: '/**' },
      { protocol: 'https', hostname: 'staging.meepleai.app', pathname: '/**' },
    ],
  },

  // Issue #1817: instrumentation.ts provides DOM polyfills for pdfjs-dist SSR
  // Note: Instrumentation is enabled by default in Next.js 16, no experimental flag needed
  experimental: {
    // Tree-shake specific packages for smaller bundles (Issue #994)
    optimizePackageImports: ['lucide-react', '@radix-ui/react-icons', 'date-fns', 'lodash'],
  },

  // Permanent redirects (all but the first, which is deliberately not)
  async redirects() {
    return [
      // ── Issue #5464 (stage 4 of #5297): the home is the library ───────────
      // `/dashboard` had no role left once the logo and the «Giochi» section pointed to `/library`,
      // and its page tree is gone. The address survives as a redirect for bookmarks and for links
      // already sent (the BE used to put it in the «account reactivated» notification).
      // 307 on purpose: a 308 stays in the browser cache and cannot be undone, and the day
      // `/dashboard` means something again nobody should have to clear their cache for it.
      // `src/__tests__/architecture/dashboard-retired.test.ts` binds this entry.
      { source: '/dashboard', destination: '/library', permanent: false },

      // ── Issue #5039: Consolidate User Routes ──────────────────────────────
      // Library sub-routes → the game page (#5315: no tabs any more; the chat has its own address)
      {
        source: '/library/games/:id/agent',
        destination: '/library/:id/agent',
        permanent: true,
      },
      {
        source: '/library/games/:id/toolkit',
        destination: '/library/:id',
        permanent: true,
      },
      { source: '/library/games/:id/faqs', destination: '/library/:id', permanent: true },
      {
        source: '/library/games/:id/reviews',
        destination: '/library/:id',
        permanent: true,
      },
      {
        source: '/library/games/:id/rules',
        destination: '/library/:id',
        permanent: true,
      },
      {
        source: '/library/games/:id/sessions',
        destination: '/library/:id',
        permanent: true,
      },
      {
        source: '/library/games/:id/strategies',
        destination: '/library/:id',
        permanent: true,
      },
      // ── Issue #871 (closed): SP6 libro-game play routes consolidation ────
      // `/library/games/:id/play/**` legacy paths from PR #794+ are bookmarkable
      // dogfood URLs; redirect to the new shorter canonical path under
      // `/library/:id/play/**`. Map deepest first so Next.js matches them
      // before any prefix-only rule.
      {
        source: '/library/games/:id/play/:campaignId/translate',
        destination: '/library/:id/play/:campaignId/translate',
        permanent: true,
      },
      {
        source: '/library/games/:id/play/:campaignId',
        destination: '/library/:id/play/:campaignId',
        permanent: true,
      },
      {
        source: '/library/games/:id/play',
        destination: '/library/:id/play',
        permanent: true,
      },
      // Issue #1004 / #4105: no catch-all for the bare `/library/games/:id`.
      // The original rationale is stale: `/library/[gameId]/layout.tsx` is no
      // longer a 4-tab layout (#2158 gave it the canonical 5-tab nav) and
      // `/library/games/[gameId]/page.tsx` is gone since PR #1037. The
      // conclusion survives for a different reason — nothing needs the
      // redirect. No production code links to the bare page form (every
      // `library/games/` hit under `apps/web/src` is the
      // `/api/v1/library/games/{id}` API namespace), and there is no
      // production environment, so no user bookmark can exist. Measured
      // 2026-10-07 while closing #4105.
      //
      // The sub-route redirects above are kept, but NOT because "they map
      // specific tab paths" — that earlier claim was false. Until 2026-10-07
      // they mapped to `?tab=` ids the tabbed page rejected, so every legacy
      // deep-link silently opened Info: the very fallback #1004 was about.
      // Since #5315 the game page has no tabs: it reads `?tab=aiChat` only (the
      // link in old notifications) and drops any other `?tab=` in silence, so
      // no redirect lands on it with a `?tab=`.
      // `src/__tests__/next-config-tab-redirects.test.ts` binds that — keep it
      // green when editing the list.
      // Happy-path testing (2026-07-11): removed the legacy `/library/wishlist`
      // → `?tab=wishlist` and `/library/private` → `?tab=private` redirects. Those
      // hub tabs were retired (see `library/_content.tsx`) but the redirects
      // survived and — since Next redirects take precedence over page routing —
      // shadowed the standalone pages `library/wishlist/page.tsx` ("My Wishlist")
      // and `library/private/page.tsx` (PrivateGamesClient), leaving both routes
      // unreachable (they landed on the hub "Tutti" tab). Those pages are the
      // canonical destinations and nav links (`contextual-tabs.ts`) point to them.
      { source: '/library/proposals', destination: '/discover?tab=proposals', permanent: true },
      { source: '/library/propose', destination: '/discover/propose', permanent: true },

      // ADR-079 (#2701): the legacy standalone `/game-nights/:id/edit` page is
      // retired in favour of the edit-overlay drawer deep-link. Safety net for any
      // link that escaped into chat/email before the migration.
      {
        source: '/game-nights/:id/edit',
        destination: '/game-nights/:id?action=edit',
        permanent: true,
      },

      // #4257: `/upload`, the RuleSpec wizard of Admin and Editor, is retired. Safety net for
      // bookmarks: the query string (`?gameId=`) is carried over. The destination is
      // Admin-only, so an Editor lands on the admin guard.
      { source: '/upload', destination: '/admin/knowledge-base/upload', permanent: true },

      // Profile / Settings consolidation
      // NOTE: the eight `/settings*` redirects that used to live here — seven per-section
      //       plus `/settings` itself — are REMOVED (#3938/#3946/#3961). They shadowed the
      //       settings hub: Next resolves config redirects BEFORE filesystem routing, so
      //       `settings/page.tsx` and `settings/[section]/page.tsx` were unreachable, and
      //       the return forward in ProfilePageContent closed the loop. The catch-all that
      //       sat further down is gone for the same reason. `/profile` stays canonical for
      //       the profile page; the settings hub is canonical for settings.
      //       Guarded by `src/config/__tests__/static-hrefs.test.ts`.
      {
        source: '/profile/achievements',
        destination: '/profile?tab=achievements',
        permanent: true,
      },
      { source: '/badges', destination: '/profile?tab=badges', permanent: true },

      // Agents
      { source: '/agent/slots', destination: '/agents?tab=slots', permanent: true },

      // Sessions & Play Records
      // Wave D.1 (Issue #735): updated from ?tab=history → ?status=completed to match
      // the v2 SessionsLibraryView URL-based filter schema (?status= not ?tab=).
      { source: '/sessions/history', destination: '/sessions?status=completed', permanent: true },
      { source: '/play-records/stats', destination: '/play-records?tab=stats', permanent: true },

      // ── Wave C.1 (Issue #581) — REMOVED /games/:id → /discover/:id redirects ──
      // Pre-Wave C.1, /games/:id and its subroutes redirected to /discover/:id?tab=...
      // (anticipating a Wave 3 Discover route that hasn't shipped). Wave C.1 brings
      // back /games/:id as a v2 brownfield route per Phase 0.5 contract:
      //   - /games/:id is now a real route (page.tsx + GameDetailViewV2 orchestrator)
      //   - /games/:id/{faqs,rules,sessions,strategies,reviews} subroutes PRESERVED
      //     unchanged per Phase 0.5 contract sez. 4.4 (legacy subroute CTA bridge)
      // Removed redirects (move to Wave 3 Discover when that route ships):
      //   '/games/:id'             → '/discover/:id'
      //   '/games/:id/faqs'        → '/discover/:id?tab=faq'
      //   '/games/:id/reviews'     → '/discover/:id?tab=reviews'
      //   '/games/:id/rules'       → '/discover/:id?tab=rules'
      //   '/games/:id/sessions'    → '/discover/:id?tab=sessions'
      //   '/games/:id/strategies'  → '/discover/:id?tab=strategies'

      // ── Legacy redirects (pre-Issue #5039) ───────────────────────────────
      // Issue #2190 (2026-06-13): retire /hub/games list page in favor of the
      // canonical multi-tab hub at /games (Asse D P2 #1899, default tab=discover).
      // The detail sub-route /hub/games/[id] remains in place (out of scope, #2118).
      {
        source: '/hub/games',
        destination: '/games?tab=discover',
        permanent: true,
      },
      // Issue #3843: Redirect old /giochi route to new /games route
      {
        source: '/giochi/:id*',
        destination: '/games/:id*',
        permanent: true,
      },
      // Legacy board-game-ai/ask redirect
      {
        source: '/board-game-ai/ask/:path*',
        destination: '/chat/new',
        permanent: true,
      },
      // Consolidamento private-games: /private-games/[id] era una route orfana
      // (zero link entranti) duplicata di /library/private/[id], oggi la pagina
      // del gioco privato (GamePage, #5315).
      {
        source: '/private-games/:id',
        destination: '/library/private/:id',
        permanent: true,
      },

      // ── Issue #5055: Game detail sub-routes (KB, agents, chats) ────────────
      {
        source: '/games/:id/knowledge-base',
        destination: '/library/:id/agent',
        permanent: true,
      },
      { source: '/games/:id/agents', destination: '/library/:id/agent', permanent: true },
      { source: '/games/:id/chats', destination: '/chat', permanent: true },
      // NOTE (Wave B.1, Issue #633): Removed legacy redirects for /games, /games/catalog, /games/add
      // — superseded by the V2 GamesLibraryView at apps/web/src/app/(authenticated)/games/page.tsx
      // which handles tab=library|catalog|kb internally and links to /games/new for adding.

      // ── Issue #5040: Admin Route Consolidation ─────────────────────────────

      // Admin AI hub (/admin/ai)
      {
        source: '/admin/agents/catalog',
        destination: '/admin/ai',
        permanent: true,
      },
      {
        source: '/admin/agents/metrics',
        destination: '/admin/ai?tab=agents&section=metrics',
        permanent: true,
      },
      {
        source: '/admin/agents/test',
        destination: '/admin/ai?tab=agents&section=test',
        permanent: true,
      },
      {
        source: '/admin/agents/test-history',
        destination: '/admin/ai?tab=agents&section=test-history',
        permanent: true,
      },
      {
        source: '/admin/agent-typologies',
        destination: '/admin/ai?tab=typologies',
        permanent: true,
      },
      {
        source: '/admin/agent-typologies/create',
        destination: '/admin/ai?tab=typologies&action=create',
        permanent: true,
      },
      {
        source: '/admin/agent-typologies/pending',
        destination: '/admin/ai?tab=typologies&section=pending',
        permanent: true,
      },
      {
        source: '/admin/agent-definitions',
        destination: '/admin/ai?tab=definitions',
        permanent: true,
      },
      {
        source: '/admin/agent-definitions/create',
        destination: '/admin/ai?tab=definitions&action=create',
        permanent: true,
      },
      {
        source: '/admin/agent-definitions/playground',
        destination: '/admin/ai?tab=definitions&section=playground',
        permanent: true,
      },
      {
        source: '/admin/ai-lab',
        destination: '/admin/ai?tab=lab',
        permanent: true,
      },
      {
        source: '/admin/ai-lab/multi-agent',
        destination: '/admin/ai?tab=lab&section=multi-agent',
        permanent: true,
      },
      {
        source: '/admin/prompts',
        destination: '/admin/ai?tab=prompts',
        permanent: true,
      },
      {
        source: '/admin/ai-models',
        destination: '/admin/ai?tab=models',
        permanent: true,
      },
      {
        source: '/admin/ai-requests',
        destination: '/admin/ai?tab=requests',
        permanent: true,
      },
      {
        source: '/admin/rag',
        destination: '/admin/ai?tab=rag',
        permanent: true,
      },
      {
        source: '/admin/rag-executions',
        destination: '/admin/ai?tab=rag&section=executions',
        permanent: true,
      },

      // Admin Content hub (/admin/content)
      {
        source: '/admin/games',
        destination: '/admin/content',
        permanent: true,
      },
      {
        source: '/admin/games/import',
        destination: '/admin/content?tab=games&section=import',
        permanent: true,
      },
      {
        source: '/admin/games/import/:path*',
        destination: '/admin/content?tab=games&section=import',
        permanent: true,
      },
      {
        source: '/admin/shared-games',
        destination: '/admin/content?tab=shared',
        permanent: true,
      },
      {
        source: '/admin/shared-games/approval-queue',
        destination: '/admin/content?tab=shared&section=approval',
        permanent: true,
      },
      {
        source: '/admin/shared-games/pending-approvals',
        destination: '/admin/content?tab=shared&section=pending',
        permanent: true,
      },
      {
        source: '/admin/shared-games/pending-deletes',
        destination: '/admin/content?tab=shared&section=pending-deletes',
        permanent: true,
      },
      {
        source: '/admin/faqs',
        destination: '/admin/content?tab=faqs',
        permanent: true,
      },
      {
        source: '/admin/pdfs',
        destination: '/admin/content?tab=kb',
        permanent: true,
      },
      {
        source: '/admin/game-sessions',
        destination: '/admin/content?tab=sessions',
        permanent: true,
      },
      // #5076: no '/admin/share-requests' redirect: the review page lives there again. The content hub never read
      // `section`, so this one led to the shared games tab.

      // Admin Analytics hub (/admin/analytics)
      {
        source: '/admin/usage-stats',
        destination: '/admin/analytics?tab=ai-usage',
        permanent: true,
      },
      {
        source: '/admin/ai-usage',
        destination: '/admin/analytics?tab=ai-usage',
        permanent: true,
      },
      {
        source: '/admin/audit-log',
        destination: '/admin/analytics?tab=audit',
        permanent: true,
      },
      {
        source: '/admin/reports',
        destination: '/admin/analytics?tab=reports',
        permanent: true,
      },
      {
        source: '/admin/api-keys',
        destination: '/admin/analytics?tab=api-keys',
        permanent: true,
      },

      // Admin Config hub (/admin/config)
      {
        source: '/admin/configuration',
        destination: '/admin/config',
        permanent: true,
      },
      {
        source: '/admin/configuration/:path*',
        destination: '/admin/config?tab=limits&section=:path',
        permanent: true,
      },
      {
        source: '/admin/feature-flags',
        destination: '/admin/config?tab=flags',
        permanent: true,
      },
      {
        source: '/admin/config/rate-limits',
        destination: '/admin/config?tab=rate-limits',
        permanent: true,
      },
      {
        source: '/admin/tier-limits',
        destination: '/admin/config?tab=limits&section=tiers',
        permanent: true,
      },
      {
        source: '/admin/wizard',
        destination: '/admin/config?tab=wizard',
        permanent: true,
      },

      // Admin Monitor hub (/admin/monitor)
      {
        source: '/admin/alerts',
        destination: '/admin/monitor',
        permanent: true,
      },
      {
        source: '/admin/alerts/config',
        destination: '/admin/monitor?tab=alerts&section=config',
        permanent: true,
      },
      {
        source: '/admin/alert-rules',
        destination: '/admin/monitor?tab=alerts&section=rules',
        permanent: true,
      },
      {
        source: '/admin/cache',
        destination: '/admin/monitor?tab=cache',
        permanent: true,
      },
      {
        source: '/admin/infrastructure',
        destination: '/admin/monitor?tab=infra',
        permanent: true,
      },
      {
        source: '/admin/services',
        destination: '/admin/monitor?tab=services',
        permanent: true,
      },
      {
        source: '/admin/command-center',
        destination: '/admin/monitor?tab=command',
        permanent: true,
      },
      {
        source: '/admin/testing',
        destination: '/admin/monitor?tab=testing',
        permanent: true,
      },
      {
        source: '/admin/bulk-export',
        destination: '/admin/monitor?tab=export',
        permanent: true,
      },

      // Admin Users hub (/admin/users)
    ];
  },

  // SEC-09: Security headers for Next.js responses (static assets bypass API middleware)
  // #1816 P2-3 — CSP `manifest-src` widened to include CF Access subdomain ONLY
  // on staging (where `/manifest.json` is gated by Cloudflare Access). Prod
  // builds keep `manifest-src 'self'`. Flag: `NEXT_PUBLIC_CSP_ALLOW_CF_ACCESS=true`.
  async headers() {
    const { buildCspHeader, isCfAccessAllowed, isLocalBlobAllowed } = require('./lib/security/csp');
    const apiBaseUrl = process.env.NEXT_PUBLIC_API_BASE || 'http://localhost:8080';
    const allowCfAccess = isCfAccessAllowed(process.env.NEXT_PUBLIC_CSP_ALLOW_CF_ACCESS);
    // #3498: E2E-only — lets the browser load MinIO presigned covers over http loopback.
    const allowLocalBlobImages = isLocalBlobAllowed(process.env.NEXT_PUBLIC_CSP_ALLOW_LOCAL_BLOB);
    return [
      {
        source: '/(.*)',
        headers: [
          { key: 'X-Frame-Options', value: 'DENY' },
          { key: 'X-Content-Type-Options', value: 'nosniff' },
          { key: 'Referrer-Policy', value: 'strict-origin-when-cross-origin' },
          {
            key: 'Permissions-Policy',
            value: 'camera=(), microphone=(), geolocation=(), payment=()',
          },
          {
            key: 'Content-Security-Policy',
            value: buildCspHeader({ apiBaseUrl, allowCfAccess, allowLocalBlobImages }),
          },
        ],
      },
      {
        // #4997: self-hosted fonts (src/styles/fonts.css). public/ is served with max-age=0 by default;
        // these names carry Google's font version, so a changed file is a new name and caching for good is safe.
        source: '/fonts/:path*',
        headers: [{ key: 'Cache-Control', value: 'public, max-age=31536000, immutable' }],
      },
    ];
  },

  // Note: API proxy is now handled by catch-all API route at app/api/[...path]/route.ts
  // This preserves Set-Cookie headers from backend (Issue #703)

  // Fix cross-origin warning from 127.0.0.1 to localhost
  allowedDevOrigins: ['127.0.0.1', 'localhost'],

  // Turbopack config (default bundler in Next.js 16)
  turbopack: {},

  // Webpack config for backward compatibility (use --webpack flag if needed)
  webpack: config => {
    // PDF.js worker configuration - only used with --webpack flag
    config.resolve.alias.canvas = false;
    config.resolve.alias.encoding = false;
    return config;
  },
};

module.exports = nextConfig;
