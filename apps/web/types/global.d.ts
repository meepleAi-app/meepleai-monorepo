/**
 * Global type declarations for test utilities and browser APIs
 */

import type { Citation } from '@/lib/api/schemas/streaming.schemas';

interface StreamingTestState {
  answer: string;
  citations: Citation[];
  confidence?: number | null;
  completed?: boolean;
  isStreaming?: boolean;
}

declare global {
  interface Window {
    /**
     * Declared so an E2E test can read the streaming state of a chat. Nothing sets or reads it today:
     * the helper and the store that did are gone.
     */
    __TEST_STREAMING_STATE__?: StreamingTestState;
  }
}

export {};
