/**
 * SyncUnavailableBanner — the live sync of a toolkit session is down (#4114).
 *
 * The session itself still works: its data is loaded and its actions answer. The toolkit pages
 * used to replace their whole content with «Error · SSE connection failed» when the stream
 * failed; this banner states the sync problem next to the content instead.
 *
 * #5351: its words come from the catalogue (`pages.toolkitSession.syncUnavailable`), in the user's language.
 */

import type { JSX } from 'react';

import { useTranslation } from '@/hooks/useTranslation';

export function SyncUnavailableBanner(): JSX.Element {
  const { t } = useTranslation();
  return (
    <div
      role="status"
      data-testid="sync-unavailable-banner"
      className="border-b border-border bg-muted px-4 py-2 text-center text-sm text-muted-foreground"
    >
      {t('pages.toolkitSession.syncUnavailable')}
    </div>
  );
}
