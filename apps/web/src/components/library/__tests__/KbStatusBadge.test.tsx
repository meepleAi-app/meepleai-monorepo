/**
 * @vitest-environment jsdom
 *
 * KbStatusBadge — the badge on the cards of `/library/private` (#5315, revisione di C3).
 *
 * The badge sits on a private game. When its PDF is read, the link goes to the page of the private game,
 * `/library/private/[id]`, where the questions on the rules are asked. It pointed at `/library/<id>/agent`, the chat
 * of a catalog game, which for a private id only forwarded to the private page after four reads.
 */

import { screen } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import { usePdfProcessingStatus } from '@/hooks/queries/usePdfProcessingStatus';

import { renderWithIntl } from '../../../__tests__/fixtures/common-fixtures';
import { KbStatusBadge } from '../KbStatusBadge';

vi.mock('@/hooks/queries/usePdfProcessingStatus', () => ({
  usePdfProcessingStatus: vi.fn(),
}));

const PRIVATE_GAME_ID = '55555555-5555-4555-8555-555555555555';

const MESSAGES = {
  'kbStatus.processing': 'Elaborazione in corso',
  'kbStatus.indexed': 'Knowledge Base pronta',
  'kbStatus.openGame': 'Vai al gioco',
  'kbStatus.openGameNamed': 'Vai al gioco {name}',
};

function renderBadge() {
  return renderWithIntl(
    <KbStatusBadge game={{ id: PRIVATE_GAME_ID, title: 'Il gioco di Marco' }} />,
    {},
    MESSAGES
  );
}

beforeEach(() => {
  vi.clearAllMocks();
});

describe('KbStatusBadge', () => {
  it('a read PDF links to the page of the private game', () => {
    (usePdfProcessingStatus as Mock).mockReturnValue({ data: { status: 'indexed' } });

    renderBadge();

    // It says where it goes: there is no agent to create (#4138), and the page is the game's. Its name says which game:
    // every ready card of the list has one, next to the card itself.
    expect(screen.getByRole('link', { name: 'Vai al gioco Il gioco di Marco' })).toHaveAttribute(
      'href',
      `/library/private/${PRIVATE_GAME_ID}`
    );
  });

  it('no link while the PDF is being read', () => {
    (usePdfProcessingStatus as Mock).mockReturnValue({ data: { status: 'processing' } });

    renderBadge();

    expect(screen.getByTestId(`kb-badge-${PRIVATE_GAME_ID}`)).toBeInTheDocument();
    expect(screen.queryByRole('link')).not.toBeInTheDocument();
  });

  it('nothing before the status is known', () => {
    (usePdfProcessingStatus as Mock).mockReturnValue({ data: undefined });

    const { container } = renderBadge();

    expect(container).toBeEmptyDOMElement();
  });
});
