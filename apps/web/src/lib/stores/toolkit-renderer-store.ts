/**
 * Toolkit Renderer Store — #2376 G5c.
 *
 * Zustand store managing parsed widget state + single-expanded accordion FSM.
 *
 * No config write path (#3954): the optimistic `updateWidgetConfig` sent
 * `PATCH /api/v1/toolkits/widgets/{id}`, a route the backend does not have, and it never
 * ran — no page calls `hydrate`, so the widgets stay empty. Persisting a widget's config
 * needs a backend route first.
 *
 * @see docs/superpowers/specs/2026-06-16-issue-2376-g5c-toolkit-renderer-design.md §4.2
 */

import { create } from 'zustand';

import type { ParsedWidget, WidgetType } from '@/lib/session-live/widget-state';
import { parseWidgetConfig } from '@/lib/session-live/widget-state';

interface BackendToolkitWidget {
  readonly id: string;
  readonly type: string;
  readonly isEnabled: boolean;
  readonly displayOrder: number;
  readonly config: string;
}

interface BackendToolkitDashboard {
  readonly widgets: ReadonlyArray<BackendToolkitWidget>;
}

interface State {
  widgets: ReadonlyArray<ParsedWidget>;
  openWidgetId: string | null;
  hydrate: (toolkit: BackendToolkitDashboard) => void;
  setOpenWidget: (id: string | null) => void;
  reset: () => void;
}

export const useToolkitRendererStore = create<State>()(set => ({
  widgets: [],
  openWidgetId: null,

  hydrate: toolkit => {
    const widgets = toolkit.widgets.map(w => ({
      id: w.id,
      type: w.type as WidgetType,
      isEnabled: w.isEnabled,
      displayOrder: w.displayOrder,
      config: parseWidgetConfig(w.type as WidgetType, w.config),
    })) as ParsedWidget[];
    set({ widgets });
  },

  setOpenWidget: id => set({ openWidgetId: id }),

  reset: () => set({ widgets: [], openWidgetId: null }),
}));
