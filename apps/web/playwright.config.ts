import path from 'path';

import { defineCoverageReporterConfig } from '@bgotink/playwright-coverage';
// import { ChromaticConfig } from '@chromatic-com/playwright'; // Type not exported in v0.12.8
import { defineConfig, devices } from '@playwright/test';

// Issue #1698: JSON reporter for the a11y post-processor (scripts/a11y-summarize).
// Only attached when A11Y_JSON_REPORT_PATH is set so other Playwright invocations
// (general e2e, smoke) do not pay the cost.
const a11yJsonReportPath = process.env.A11Y_JSON_REPORT_PATH;
const a11yJsonReporter: Array<[string, { outputFile: string }]> = a11yJsonReportPath
  ? [['json', { outputFile: a11yJsonReportPath }]]
  : [];

// Issue #2009: Prometheus reporter configuration (typed for TypeScript)
// eslint-disable-next-line @typescript-eslint/no-explicit-any -- Playwright reporter config allows flexible structure
const prometheusReporter: any[] = process.env.PROMETHEUS_REMOTE_WRITE_URL
  ? [
      [
        'playwright-prometheus-remote-write-reporter',
        {
          // Prometheus Remote Write endpoint
          url: process.env.PROMETHEUS_REMOTE_WRITE_URL || 'http://localhost:9090/api/v1/write',

          // Authentication (if required)
          headers: process.env.PROMETHEUS_API_KEY
            ? {
                Authorization: `Bearer ${process.env.PROMETHEUS_API_KEY}`,
              }
            : {},

          // Metric prefix (default: 'pw_', we use 'playwright_' for clarity)
          prefix: 'playwright_',

          // Additional labels attached to all metrics
          labels: {
            environment: process.env.NODE_ENV || 'test',
            project: 'meepleai',
            team: 'qa',
            shard: process.env.SHARD_INDEX || 'unknown',
            total_shards: process.env.TOTAL_SHARDS || '1',
          },

          // Environment variables to expose as labels (be careful with secrets!)
          env: {
            CI: process.env.CI || 'false',
            GITHUB_REF_NAME: process.env.GITHUB_REF_NAME || 'local',
          },
        },
      ],
    ]
  : [];

export default defineConfig({
  testDir: './e2e',
  // e2e/audit/ ha una config propria (playwright.audit.config.ts): quegli spec
  // fanno login VERO, senza PLAYWRIGHT_AUTH_BYPASS, e scrivono le evidenze su
  // disco. I progetti desktop-*/mobile-* qui sotto ereditano testDir './e2e' con
  // il testMatch di default, quindi senza questa esclusione `pnpm test:e2e` li
  // raccoglierebbe e fallirebbe sullo storageState assente (#3837).
  //
  // #5413: lo stesso per e2e/storybook/, che ha la sua config
  // (playwright.storybook.config.ts, che costruisce e serve Storybook): qui i suoi
  // spec finivano in desktop-chrome contro l'app, dove /iframe.html non esiste.
  testIgnore: ['**/audit/**', '**/storybook/**'],
  // #3901: il `testMatch` di default di Playwright include anche `**/*.test.ts`.
  // Sotto e2e/ ci sono 4 unit test vitest in `__tests__/` (helper e manifest):
  // Playwright li raccoglieva e li caricava, e ognuno importa `vitest` ->
  // "Vitest cannot be imported in a CommonJS module using require()". Quattro
  // file, quattro errori, e la collection abortiva PRIMA di eseguire qualunque
  // test: `Test Count: 0` su tutti e 13 i job. Nel repo la convenzione e' netta
  // — 395 `.spec.ts` sono E2E, i `.test.ts` sono unit e restano a vitest.
  testMatch: '**/*.spec.ts',
  timeout: process.env.CI === 'true' ? 90000 : 60000, // Issue #20375956158: 90s in CI for accessibility tests, 60s local
  fullyParallel: process.env.CI !== 'true', // Issue #1868: Disable parallel in CI to prevent axe-core race conditions
  forbidOnly: process.env.CI === 'true',
  retries: process.env.CI === 'true' ? 2 : 0, // Issue #2008: Retry strategy - CI transient failures, local fast feedback
  workers: process.env.CI === 'true' ? 1 : 2, // Issue #1868: Single worker in CI for stability, 2 local for speed
  // Issue #2007: Add global setup/teardown for server health checks
  globalSetup: require.resolve('./e2e/global-setup.ts'),
  globalTeardown: require.resolve('./e2e/global-teardown.ts'),
  // Issue #1498: E2E Code Coverage Reporting
  // Issue #2009: Prometheus Metrics Export for Production-Grade Observability
  reporter: [
    [process.env.CI === 'true' ? 'dot' : 'html'], // Standard reporters
    [
      '@bgotink/playwright-coverage',
      defineCoverageReporterConfig({
        // Path to the root files should be resolved from (repository root)
        sourceRoot: path.resolve(__dirname, '../..'),
        // Files to ignore in coverage
        exclude: [
          // Test files
          '**/e2e/**',
          '**/__tests__/**',
          '**/*.test.{ts,tsx}',
          '**/*.spec.{ts,tsx}',
          // Generated files
          '**/generated/**',
          '**/.next/**',
          '**/node_modules/**',
          // Build artifacts
          '**/dist/**',
          '**/build/**',
          '**/coverage/**',
          '**/playwright-report/**',
          // Configuration files
          '**/*.config.{js,ts}',
          '**/scripts/**',
          // Storybook
          '**/.storybook/**',
          '**/*.stories.{ts,tsx}',
        ],
        // Directory in which to write coverage reports
        resultDir: path.resolve(__dirname, 'coverage-e2e'),
        // Istanbul reporters to use
        reports: ['lcov', 'html', 'json', 'text-summary'],
        // Watermarks for coverage thresholds (issue #1498: start conservative)
        watermarks: {
          statements: [30, 60],
          functions: [30, 60],
          branches: [30, 60],
          lines: [30, 60],
        },
      }),
    ],
    ...prometheusReporter, // Type-safe spread of Prometheus reporter
    // Issue #3082 Phase B: Duration tracking for shard balancing
    ['./e2e/reporters/duration-reporter.ts'],
    // Issue #1698: see a11yJsonReporter at top of file. The wrapper in
    // package.json (`test:a11y:e2e`) sets A11Y_JSON_REPORT_PATH to enable the
    // reporter; the resulting JSON is consumed by scripts/a11y-summarize.cli.ts
    // for fail-class categorization + $GITHUB_STEP_SUMMARY emission.
    ...a11yJsonReporter,
  ],
  use: {
    baseURL: 'http://localhost:3000',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    video: 'retain-on-failure',
    actionTimeout: 10000, // 10s for clicks/fills
    navigationTimeout: 60000, // 60s for page.goto (increased for dev server)

    // The app adopts the browser's language after mount (IntlProvider), and the specs select by English
    // words ("Continue", "Not enabled", "Digit 1"…). en-US is also Playwright's default: stated here so a
    // machine or project that changes the browser language does not silently turn the interface Italian.
    locale: 'en-US',

    // Chromatic Playwright fixture options
    // TODO: Check if these options still exist in current Chromatic version
    // disableAutoSnapshot: false, // Auto-capture at end of test
    // cropToViewport: false, // Capture full page
    launchOptions: {
      args: [
        '--no-sandbox',
        '--disable-setuid-sandbox',
        '--disable-dev-shm-usage',
        '--disable-accelerated-2d-canvas',
        '--disable-gpu',
        // Removed --single-process: causes "Target page has been closed" errors (#797)
      ],
    },
  },

  projects: [
    // Desktop - Multi-browser (Chrome, Firefox, Safari)
    // Issue #1497: Added Firefox and Safari for comprehensive desktop testing
    {
      name: 'desktop-chrome',
      use: {
        ...devices['Desktop Chrome'],
        viewport: { width: 1920, height: 1080 },
      },
    },
    {
      name: 'desktop-firefox',
      use: {
        ...devices['Desktop Firefox'],
        viewport: { width: 1920, height: 1080 },
      },
    },
    {
      name: 'desktop-safari',
      use: {
        ...devices['Desktop Safari'],
        viewport: { width: 1920, height: 1080 },
        // Override top-level chromium launchOptions — webkit does not accept
        // `--no-sandbox` etc. Without this, ubuntu CI runners fail with
        // "Unknown option --no-sandbox". Consistency with mobile-safari below.
        // Epic library-to-game post-review M2.
        launchOptions: {
          args: [],
        },
      },
    },

    // Mobile - Chrome + Safari (iOS simulation critical for market coverage)
    // Issue #1497: Added Safari for iOS browser testing
    {
      name: 'mobile-chrome',
      use: {
        ...devices['Pixel 5'],
        viewport: { width: 390, height: 844 },
      },
    },
    {
      name: 'mobile-safari',
      use: {
        ...devices['iPhone 13'],
        viewport: { width: 390, height: 844 },
        // Override top-level chromium launchOptions — webkit does not accept
        // `--no-sandbox` etc. Without this, ubuntu runners fail with
        // "Unknown option --no-sandbox". Epic library-to-game T2.
        launchOptions: {
          args: [],
        },
      },
    },

    // Tablet - Chrome only (cost optimization, diminishing returns for tablet multi-browser)
    {
      name: 'tablet-chrome',
      use: {
        ...devices['Galaxy Tab S4'],
        viewport: { width: 1024, height: 1366 },
      },
    },

    // Demo Alpha Happy Path - Mobile (Pixel 5) - local + staging targets
    // Run: pnpm exec playwright test --project=demo-mobile-local --headed
    {
      name: 'demo-mobile-local',
      testDir: './e2e/demo',
      testMatch: /alpha-happy-path\.spec\.ts/,
      use: {
        ...devices['Pixel 5'],
        viewport: { width: 390, height: 844 },
        baseURL: 'http://localhost:3000',
        screenshot: 'on',
        video: 'retain-on-failure',
        trace: 'retain-on-failure',
      },
      fullyParallel: false,
      workers: 1,
      timeout: 15 * 60_000,
      retries: 0,
    },
    {
      name: 'demo-mobile-staging',
      testDir: './e2e/demo',
      testMatch: /alpha-happy-path\.spec\.ts/,
      use: {
        ...devices['Pixel 5'],
        viewport: { width: 390, height: 844 },
        baseURL: 'https://meepleai.app',
        screenshot: 'on',
        video: 'retain-on-failure',
        trace: 'retain-on-failure',
        // Cloudflare Access Service Token headers (required for meepleai.app SSO bypass)
        extraHTTPHeaders: {
          'CF-Access-Client-Id': process.env.CF_ACCESS_CLIENT_ID ?? '',
          'CF-Access-Client-Secret': process.env.CF_ACCESS_CLIENT_SECRET ?? '',
        },
      },
      fullyParallel: false,
      workers: 1,
      timeout: 20 * 60_000, // staging più lento + slowMo
      retries: 0,
    },

    // Admin First-Time Setup - Serial execution for first-time deployment validation
    {
      name: 'admin-first-time-setup',
      testDir: './e2e/admin-first-time-setup',
      use: {
        ...devices['Desktop Chrome'],
        viewport: { width: 1920, height: 1080 },
        storageState: undefined, // No auth state initially
        trace: 'on-first-retry',
        video: 'retain-on-failure',
      },
      fullyParallel: false, // Serial execution - order matters
      workers: 1, // Single worker to maintain state
      timeout: 120000, // 2 min per test (PDF processing takes time)
      // Optional: Testcontainers integration (enable with E2E_USE_TESTCONTAINERS=true)
      testMatch: /.*\.spec\.ts/,
      // Project-specific setup/teardown (optional Testcontainers)
      // Uncomment to enable isolated infrastructure:
      // globalSetup: require.resolve('./e2e/admin-first-time-setup/setup.ts'),
      // globalTeardown: require.resolve('./e2e/admin-first-time-setup/teardown.ts'),
    },

    // Admin User Onboarding - Serial execution targeting local or staging environments
    {
      name: 'onboarding-local',
      testDir: './e2e/flows',
      testMatch: /admin-user-onboarding\.spec\.ts/,
      use: {
        ...devices['Desktop Chrome'],
        baseURL: 'http://localhost:3000',
      },
      fullyParallel: false,
      workers: 1,
      timeout: 180_000,
    },
    {
      name: 'onboarding-staging',
      testDir: './e2e/flows',
      testMatch: /admin-user-onboarding\.spec\.ts/,
      use: {
        ...devices['Desktop Chrome'],
        baseURL: 'https://meepleai.app',
      },
      fullyParallel: false,
      workers: 1,
      timeout: 180_000,
    },

    // Visual regression projects (mockup-baseline, visual-migrated, v2-states,
    // conformity-{bootstrap,verify}) removed via PR removing the visual-gate
    // suite. Replacement = manual designer review on PRs + e2e/flows behavioral
    // suites. Mockup HTML server on :5174 also removed.

    // Admin Embedding Flow — local dev and integration environments
    {
      name: 'embedding-flow-local',
      testDir: './e2e/flows',
      testMatch: /admin-embedding-flow\.spec\.ts/,
      use: {
        ...devices['Desktop Chrome'],
        baseURL: 'http://localhost:3000',
      },
      fullyParallel: false,
      workers: 1,
      timeout: 300_000, // 5 min — embedding jobs can be slow
    },
    {
      name: 'embedding-flow-integration',
      testDir: './e2e/flows',
      testMatch: /admin-embedding-flow\.spec\.ts/,
      use: {
        ...devices['Desktop Chrome'],
        baseURL: process.env.E2E_BASE_URL ?? 'http://localhost:3000',
      },
      fullyParallel: false,
      workers: 1,
      timeout: 300_000,
    },
  ],

  // Issue #2008: Disable webServer in parallel mode to prevent port conflicts.
  // When PARALLEL_E2E=true, the server is started once by scripts/run-parallel-e2e.js
  // and all shards reuse it.
  //
  // Visual-gate removal: the mockup static server (port 5174) is gone — only
  // the Next.js webserver remains, so no array wrapping needed.
  webServer:
    process.env.PLAYWRIGHT_SKIP_WEB_SERVER === '1' || process.env.PARALLEL_E2E === 'true'
      ? undefined
      : {
          // Issue #2007 Phase 2: Use production server in CI for stability.
          // Dev server crashes after ~48 minutes under sustained test load.
          // Production build is already created by CI workflow (pnpm build).
          // Issue #2247: Heap increase LOCAL ONLY (dev server memory leak mitigation).
          // FORCE_PRODUCTION_SERVER=true forces `next start` outside CI too: the error-state a11y
          // tests overflowed the dev server's heap (commit f98860a1c4, 2025-12-21; the issue
          // number it cites, #2261, now points to an unrelated PR in this repository).
          command:
            process.env.CI === 'true' || process.env.FORCE_PRODUCTION_SERVER === 'true'
              ? 'node ./node_modules/next/dist/bin/next start -p 3000'
              : 'node --max-old-space-size=8192 ./node_modules/next/dist/bin/next dev -p 3000',
          url: 'http://localhost:3000',
          reuseExistingServer: !process.env.CI,
          timeout: 180 * 1000, // 3min for server startup
          // E2E test auth bypass: allows Playwright tests to mock auth via page.route()
          // without needing a running backend for session validation.
          // `next dev` allows it by NODE_ENV. Under `next start` (CI, FORCE_PRODUCTION_SERVER)
          // NODE_ENV is 'production' and proxy.ts refuses it unless
          // PLAYWRIGHT_AUTH_BYPASS_ALLOW_PRODUCTION says otherwise: without it every spec that
          // seeds a fake session cookie lands on /login (#4980). Both are read at runtime,
          // so they apply to the server Playwright starts and to nothing else.
          // ⚠️ A NEXT_PUBLIC_* value here reaches `next start` only if the build did not
          // define it: a value defined during `next build` (e.g. in .env.local) is inlined.
          env: {
            PLAYWRIGHT_AUTH_BYPASS: 'true',
            PLAYWRIGHT_AUTH_BYPASS_ALLOW_PRODUCTION: 'true',
            // ADR-051 M2.1 — Mechanic Extractor AI Validation surfaces are gated
            // by this Next.js public flag and 404 via `notFound()` when off.
            NEXT_PUBLIC_MECHANIC_VALIDATION_ENABLED: 'true',
          },
        },
});
