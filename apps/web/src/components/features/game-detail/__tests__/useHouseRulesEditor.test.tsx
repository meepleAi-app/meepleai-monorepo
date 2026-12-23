/**
 * @vitest-environment jsdom
 *
 * useHouseRulesEditor — #5315: where the focus goes when the dialog of the delete confirmation closes
 * (`onConfirmDeleteCloseAutoFocus`, the `onCloseAutoFocus` of `ConfirmModal`). Radix gives the focus back only to a
 * `DialogTrigger`, which `ConfirmModal` does not have: without this the focus fell on the body.
 *
 * The rows are plain buttons in the page, registered through the refs as a rendering does, but not in the order of the
 * page: a ref is called again whenever its row renders, so the order of the calls is not the order of the rows.
 */

import { act, renderHook } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { useHouseRulesEditor, type HouseRulesEditor } from '../useHouseRulesEditor';

interface Row {
  readonly edit: HTMLButtonElement;
  readonly trash: HTMLButtonElement;
}

/** The rows of the list, in the order of the page; their buttons registered in `registered` order. */
function rowsInPage(
  editor: HouseRulesEditor,
  ids: readonly string[],
  registered: readonly string[] = ids
): Record<string, Row> {
  const list = document.createElement('ul');
  const rows: Record<string, Row> = {};
  for (const id of ids) {
    const item = document.createElement('li');
    const edit = document.createElement('button');
    const trash = document.createElement('button');
    item.append(edit, trash);
    list.append(item);
    rows[id] = { edit, trash };
  }
  document.body.append(list);
  for (const id of registered) {
    editor.editButtonRef(id)(rows[id].edit);
    editor.deleteButtonRef(id)(rows[id].trash);
  }
  return rows;
}

/** The event Radix sends when the dialog has closed. */
function closeAutoFocusEvent(): Event {
  return new Event('focusScope.autoFocusOnUnmount', { cancelable: true });
}

function renderEditor() {
  return renderHook(() =>
    useHouseRulesEditor({ onAdd: vi.fn(), onUpdate: vi.fn(), onDelete: vi.fn() })
  );
}

function confirmDeleteOf(result: { current: HouseRulesEditor }, ruleId: string): Event {
  act(() => result.current.askDelete(ruleId));
  act(() => result.current.confirmDelete());
  const event = closeAutoFocusEvent();
  result.current.onConfirmDeleteCloseAutoFocus(event);
  return event;
}

afterEach(() => {
  document.body.replaceChildren();
});

describe('useHouseRulesEditor — the focus after the delete confirmation (#5315)', () => {
  it.each([
    ['a', 'b', 'the first rule: the one after it'],
    ['b', 'c', 'a rule in the middle: the one after it'],
    ['c', 'b', 'the last rule: the one before it'],
  ])('deleted %s, the focus goes to the Modifica of %s (%s)', (deleted, neighbour) => {
    const { result } = renderEditor();
    const rows = rowsInPage(result.current, ['a', 'b', 'c'], ['c', 'a', 'b']);

    const event = confirmDeleteOf(result, deleted);

    expect(rows[neighbour].edit).toHaveFocus();
    // Taken over: Radix does not move the focus after it.
    expect(event.defaultPrevented).toBe(true);
  });

  it('the rule being edited has no Modifica: the focus goes to the next one that has', () => {
    const { result } = renderEditor();
    const rows = rowsInPage(result.current, ['a', 'b', 'c']);
    // The row of b is being edited: its Modifica is not in the page.
    result.current.editButtonRef('b')(null);

    confirmDeleteOf(result, 'a');

    expect(rows.c.edit).toHaveFocus();
  });

  it('no rule left: the focus goes to the button that opens the form of a new rule', () => {
    const { result } = renderEditor();
    const add = document.createElement('button');
    document.body.append(add);
    result.current.addButtonRef(add);
    rowsInPage(result.current, ['a']);

    const event = confirmDeleteOf(result, 'a');

    expect(add).toHaveFocus();
    expect(event.defaultPrevented).toBe(true);
  });

  it('cancelled: the focus goes back to the Elimina of that rule', () => {
    const { result } = renderEditor();
    const rows = rowsInPage(result.current, ['a', 'b']);
    act(() => result.current.askDelete('b'));
    act(() => result.current.cancelDelete());

    const event = closeAutoFocusEvent();
    result.current.onConfirmDeleteCloseAutoFocus(event);

    expect(rows.b.trash).toHaveFocus();
    expect(event.defaultPrevented).toBe(true);
  });

  // Nowhere to go (no other rule, and no button for a new one): Radix keeps its own behaviour.
  it('with nowhere to go it leaves the focus to the dialog', () => {
    const { result } = renderEditor();
    rowsInPage(result.current, ['a']);

    const event = confirmDeleteOf(result, 'a');

    expect(event.defaultPrevented).toBe(false);
  });

  it('a dialog that closes with no confirmation asked leaves the focus to the dialog', () => {
    const { result } = renderEditor();
    rowsInPage(result.current, ['a']);

    const event = closeAutoFocusEvent();
    result.current.onConfirmDeleteCloseAutoFocus(event);

    expect(event.defaultPrevented).toBe(false);
  });
});

/** A write that waits: `refuse` rejects it. */
function pendingWrite(): {
  readonly write: () => Promise<void>;
  readonly refuse: (error: Error) => void;
} {
  let refuse: (error: Error) => void = () => {};
  return {
    write: () =>
      new Promise<void>((_resolve, reject) => {
        refuse = reject;
      }),
    refuse: error => refuse(error),
  };
}

const RULE = {
  id: 'r1',
  description: 'Si pesca una carta.',
  addedAt: '2026-12-01T10:00:00Z',
  source: 'UserAdded',
};
const OTHER = {
  id: 'r2',
  description: 'Il primo turno salta.',
  addedAt: '2026-12-01T10:00:00Z',
  source: 'UserAdded',
};

describe('useHouseRulesEditor — an edit the server refuses (#5419)', () => {
  it('comes back in the edit of its rule, with the text that was refused', async () => {
    const pending = pendingWrite();
    const onUpdate = vi.fn(pending.write);
    const { result } = renderHook(() =>
      useHouseRulesEditor({ onAdd: vi.fn(), onUpdate, onDelete: vi.fn() })
    );
    act(() => result.current.startEdit(RULE));
    act(() => result.current.setEditValue('  Si pescano due carte.  '));
    act(() => result.current.submitEdit());
    expect(onUpdate).toHaveBeenCalledWith('r1', 'Si pescano due carte.');
    expect(result.current.editingId).toBeNull();

    await act(async () => pending.refuse(new Error('HTTP 400')));

    expect(result.current.editingId).toBe('r1');
    expect(result.current.editValue).toBe('Si pescano due carte.');
  });

  it('does not take the place of another edit opened meanwhile', async () => {
    const pending = pendingWrite();
    const { result } = renderHook(() =>
      useHouseRulesEditor({ onAdd: vi.fn(), onUpdate: vi.fn(pending.write), onDelete: vi.fn() })
    );
    act(() => result.current.startEdit(RULE));
    act(() => result.current.setEditValue('Si pescano due carte.'));
    act(() => result.current.submitEdit());
    act(() => result.current.startEdit(OTHER));
    act(() => result.current.setEditValue('Il primo turno salta, a metà'));

    await act(async () => pending.refuse(new Error('HTTP 400')));

    expect(result.current.editingId).toBe('r2');
    expect(result.current.editValue).toBe('Il primo turno salta, a metà');
  });

  it('a write that succeeds does not reopen anything', async () => {
    let accept: () => void = () => {};
    const onUpdate = vi.fn(
      () =>
        new Promise<void>(resolve => {
          accept = resolve;
        })
    );
    const { result } = renderHook(() =>
      useHouseRulesEditor({ onAdd: vi.fn(), onUpdate, onDelete: vi.fn() })
    );
    act(() => result.current.startEdit(RULE));
    act(() => result.current.setEditValue('Si pescano due carte.'));
    act(() => result.current.submitEdit());

    await act(async () => accept());

    expect(result.current.editingId).toBeNull();
    expect(result.current.editValue).toBe('');
  });
});

describe('useHouseRulesEditor — a new rule the server refuses (#5315)', () => {
  it('comes back in the form over a draft of blanks only', async () => {
    let refuse: (error: Error) => void = () => {};
    const onAdd = vi.fn(
      () =>
        new Promise<void>((_resolve, reject) => {
          refuse = reject;
        })
    );
    const { result } = renderHook(() =>
      useHouseRulesEditor({ onAdd, onUpdate: vi.fn(), onDelete: vi.fn() })
    );
    act(() => result.current.openAdd());
    act(() => result.current.setAddValue('  La prima regola.  '));
    act(() => result.current.submitAdd());
    expect(onAdd).toHaveBeenCalledWith('La prima regola.');
    act(() => result.current.openAdd());
    act(() => result.current.setAddValue('   '));

    await act(async () => refuse(new Error('HTTP 500')));

    expect(result.current.addOpen).toBe(true);
    expect(result.current.addValue).toBe('La prima regola.');
  });
});
