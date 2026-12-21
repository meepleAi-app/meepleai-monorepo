import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';

import { useToolkitRendererStore } from '../toolkit-renderer-store';

describe('useToolkitRendererStore', () => {
  beforeEach(() => {
    useToolkitRendererStore.getState().reset();
    vi.spyOn(console, 'warn').mockImplementation(() => {});
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('hydrate parses backend widgets into typed config', () => {
    useToolkitRendererStore.getState().hydrate({
      widgets: [
        {
          id: 'w1',
          type: 'NoteManager',
          isEnabled: true,
          displayOrder: 0,
          config: JSON.stringify({ text: 'hello' }),
        },
      ],
    });
    const { widgets } = useToolkitRendererStore.getState();
    expect(widgets.length).toBe(1);
    expect(widgets[0]?.type).toBe('NoteManager');
    if (widgets[0]?.type === 'NoteManager') {
      expect(widgets[0].config.text).toBe('hello');
    }
  });

  it('setOpenWidget updates openWidgetId', () => {
    useToolkitRendererStore.getState().setOpenWidget('w1');
    expect(useToolkitRendererStore.getState().openWidgetId).toBe('w1');
    useToolkitRendererStore.getState().setOpenWidget(null);
    expect(useToolkitRendererStore.getState().openWidgetId).toBeNull();
  });
});
