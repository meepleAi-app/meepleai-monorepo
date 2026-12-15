import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { axe, toHaveNoViolations } from 'jest-axe';
import type { ReactNode } from 'react';

import * as client from '@/lib/api/gamebook-campaigns';

import { CampaignSetupDrawer } from '../CampaignSetupDrawer';

expect.extend(toHaveNoViolations);

vi.mock('@/lib/api/gamebook-campaigns');
const pushSpy = vi.fn();
vi.mock('next/navigation', () => ({
  useRouter: () => ({ push: pushSpy }),
}));

// Deterministic owner display name so the Host roster entry is stable (#2917).
const ownerDisplayName = vi.hoisted(() => ({ current: 'Owner' as string | null }));
vi.mock('@/hooks/queries/useCurrentUser', () => ({
  useCurrentUser: () => ({
    data: {
      id: 'owner-1',
      email: 'owner@example.com',
      displayName: ownerDisplayName.current,
      role: 'user',
    },
  }),
}));

/**
 * Force desktop mode so Radix Dialog is used instead of Vaul.
 * Vaul requires PointerEvent capture, scrollIntoView, and transform parsing
 * APIs that jsdom does not implement. Radix Dialog renders cleanly in jsdom.
 */
function installDesktopMatchMedia(): void {
  Object.defineProperty(window, 'matchMedia', {
    configurable: true,
    writable: true,
    value: vi.fn().mockReturnValue({
      matches: true, // (min-width: 768px) → true → desktop mode
      media: '(min-width: 768px)',
      addEventListener: () => {},
      removeEventListener: () => {},
      onchange: null,
    }),
  });
}

function wrap(ui: ReactNode) {
  const qc = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
  return render(<QueryClientProvider client={qc}>{ui}</QueryClientProvider>);
}

beforeEach(() => {
  ownerDisplayName.current = 'Owner';
  installDesktopMatchMedia();
  pushSpy.mockReset();
  vi.clearAllMocks();
});

afterEach(() => {
  vi.restoreAllMocks();
});

// ─── Step 1: Name + Preset ───────────────────────────────────────────────────

describe('CampaignSetupDrawer — Step 1 (Name + Preset)', () => {
  it('renders title input + 3 preset radios when opened', () => {
    wrap(
      <CampaignSetupDrawer gameId="g1" gameTitle="Nanolith" open={true} onOpenChange={() => {}} />
    );

    expect(screen.getByTestId('campaign-setup-title')).toBeVisible();

    const radios = screen.getAllByRole('radio');
    expect(radios).toHaveLength(3);

    // Default preset "Gruppo A · I ragazzi" should be checked
    const groupARadio = screen.getByText('Gruppo A · I ragazzi').closest('[role="radio"]');
    expect(groupARadio).toHaveAttribute('aria-checked', 'true');
  });

  it('disables Next button when title is 2 chars or shorter', async () => {
    const user = userEvent.setup();
    wrap(
      <CampaignSetupDrawer gameId="g1" gameTitle="Nanolith" open={true} onOpenChange={() => {}} />
    );

    const titleInput = screen.getByTestId('campaign-setup-title');
    await user.clear(titleInput);
    await user.type(titleInput, 'ab');

    expect(screen.getByTestId('campaign-setup-next')).toBeDisabled();
    expect(screen.getByText(/almeno 3 caratteri/i)).toBeInTheDocument();
  });

  it('enables Next button when title is 3+ chars', async () => {
    const user = userEvent.setup();
    wrap(
      <CampaignSetupDrawer gameId="g1" gameTitle="Nanolith" open={true} onOpenChange={() => {}} />
    );

    const titleInput = screen.getByTestId('campaign-setup-title');
    await user.clear(titleInput);
    await user.type(titleInput, 'abc');

    expect(screen.getByTestId('campaign-setup-next')).not.toBeDisabled();
  });

  it('switches preset and updates aria-checked', async () => {
    const user = userEvent.setup();
    wrap(
      <CampaignSetupDrawer gameId="g1" gameTitle="Nanolith" open={true} onOpenChange={() => {}} />
    );

    // Click on "Gruppo B · Coppia" radio
    const gruppoBText = screen.getByText('Gruppo B · Coppia');
    const gruppoBRadio = gruppoBText.closest('[role="radio"]');
    await user.click(gruppoBRadio!);

    expect(gruppoBRadio).toHaveAttribute('aria-checked', 'true');

    // Gruppo A should now be unchecked
    const gruppoAText = screen.getByText('Gruppo A · I ragazzi');
    const gruppoARadio = gruppoAText.closest('[role="radio"]');
    expect(gruppoARadio).toHaveAttribute('aria-checked', 'false');
  });

  it('jest-axe smoke on step 1 default render', async () => {
    const { container } = wrap(
      <CampaignSetupDrawer gameId="g1" gameTitle="Nanolith" open={true} onOpenChange={() => {}} />
    );

    await waitFor(() => screen.getByTestId('campaign-setup-title'));

    // aria-hidden-focus may fire for Radix portal elements mounted outside test container
    const results = await axe(container, {
      rules: { 'aria-hidden-focus': { enabled: false } },
    });
    expect(results).toHaveNoViolations();
  });
});

// ─── Step 2: Players ─────────────────────────────────────────────────────────

describe('CampaignSetupDrawer — Step 2 (Players)', () => {
  // #4770: the Host's name is shown to every player at the table; an email address is not a name.
  it('without a profile name the owner is «Tu», never the email address', async () => {
    ownerDisplayName.current = null;
    const user = userEvent.setup();
    wrap(
      <CampaignSetupDrawer gameId="g1" gameTitle="Nanolith" open={true} onOpenChange={() => {}} />
    );
    const titleInput = screen.getByTestId('campaign-setup-title');
    await user.clear(titleInput);
    await user.type(titleInput, 'Test campaign');
    await user.click(screen.getByTestId('campaign-setup-next'));

    expect(screen.getByText('Tu')).toBeInTheDocument();
    expect(screen.queryByText(/owner@example\.com/)).toBeNull();
  });

  it('renders the editable roster (owner host + preset guests) for group-a', async () => {
    const user = userEvent.setup();
    wrap(
      <CampaignSetupDrawer gameId="g1" gameTitle="Nanolith" open={true} onOpenChange={() => {}} />
    );

    // Type a valid title so Next is enabled
    const titleInput = screen.getByTestId('campaign-setup-title');
    await user.clear(titleInput);
    await user.type(titleInput, 'Test campaign');

    await user.click(screen.getByTestId('campaign-setup-next'));

    // PlayerSetup shows the roster: Host = real owner display name (NOT demo "Aaron"),
    // plus the preset guests Marco / Giulia / Luca.
    expect(screen.getByText('Owner')).toBeInTheDocument();
    expect(screen.queryByText('Aaron')).not.toBeInTheDocument();
    expect(screen.getByText('Marco')).toBeInTheDocument();
    expect(screen.getByText('Giulia')).toBeInTheDocument();
    expect(screen.getByText('Luca')).toBeInTheDocument();

    // Host role badge is present (PlayerSetup renders a "Host" role toggle).
    expect(screen.getByRole('button', { name: /Ruolo di Owner: Host/ })).toBeInTheDocument();

    // The add-player affordance is now ENABLED: an input + a real "Aggiungi" button.
    expect(screen.getByLabelText('Nome nuovo giocatore')).toBeEnabled();
    const addButton = screen.getByRole('button', { name: /^Aggiungi$/ });
    expect(addButton).not.toHaveAttribute('aria-disabled', 'true');
  });

  it('adding a player extends the roster', async () => {
    const user = userEvent.setup();
    wrap(
      <CampaignSetupDrawer gameId="g1" gameTitle="Nanolith" open={true} onOpenChange={() => {}} />
    );

    const titleInput = screen.getByTestId('campaign-setup-title');
    await user.clear(titleInput);
    await user.type(titleInput, 'Test campaign');
    await user.click(screen.getByTestId('campaign-setup-next'));

    // Add a new player via the enabled input + button.
    const nameInput = screen.getByLabelText('Nome nuovo giocatore');
    await user.type(nameInput, 'Priya');
    await user.click(screen.getByRole('button', { name: /^Aggiungi$/ }));

    expect(screen.getByText('Priya')).toBeInTheDocument();
  });

  it('shows agent suggestion card with player count', async () => {
    const user = userEvent.setup();
    wrap(
      <CampaignSetupDrawer gameId="g1" gameTitle="Nanolith" open={true} onOpenChange={() => {}} />
    );

    const titleInput = screen.getByTestId('campaign-setup-title');
    await user.clear(titleInput);
    await user.type(titleInput, 'Test campaign');
    await user.click(screen.getByTestId('campaign-setup-next'));

    // Agent suggestion card reflects the live roster length (4 for group-a).
    expect(screen.getByText(/Nanolith Tutor/)).toBeInTheDocument();
    expect(screen.getByText(/4 giocatori/)).toBeInTheDocument();
  });
});

// ─── Step 3: Confirm ─────────────────────────────────────────────────────────

describe('CampaignSetupDrawer — Step 3 (Confirm)', () => {
  it('renders review card with campaign metadata', async () => {
    const user = userEvent.setup();
    wrap(
      <CampaignSetupDrawer gameId="g1" gameTitle="Nanolith" open={true} onOpenChange={() => {}} />
    );

    const titleInput = screen.getByTestId('campaign-setup-title');
    await user.clear(titleInput);
    await user.type(titleInput, 'Test campaign');

    // Step 1 → 2
    await user.click(screen.getByTestId('campaign-setup-next'));
    // Step 2 → 3
    await user.click(screen.getByTestId('campaign-setup-next'));

    // Review card
    expect(screen.getByTestId('campaign-setup-review')).toBeInTheDocument();

    // Campaign title heading
    expect(screen.getByText('Test campaign')).toBeInTheDocument();

    // Preset row (still shown for context)
    expect(screen.getByText('Preset')).toBeInTheDocument();
    expect(screen.getByText('Gruppo A · I ragazzi')).toBeInTheDocument();

    // Giocatori row shows the REAL roster (owner Host + guests), not the demo preset.
    expect(screen.getByText('Owner · Marco · Giulia · Luca')).toBeInTheDocument();

    // Submit button
    expect(screen.getByTestId('campaign-setup-submit')).toBeInTheDocument();
  });
});

// ─── Footer + Submit ─────────────────────────────────────────────────────────

describe('CampaignSetupDrawer — Footer + Submit', () => {
  it('Back button text changes from "Annulla" on step 1 to "← Indietro" on step 2+', async () => {
    const user = userEvent.setup();
    wrap(
      <CampaignSetupDrawer gameId="g1" gameTitle="Nanolith" open={true} onOpenChange={() => {}} />
    );

    // Step 1: Back button says "Annulla"
    expect(screen.getByTestId('campaign-setup-back')).toHaveTextContent(/Annulla/);

    // Advance to step 2
    const titleInput = screen.getByTestId('campaign-setup-title');
    await user.clear(titleInput);
    await user.type(titleInput, 'Test campaign');
    await user.click(screen.getByTestId('campaign-setup-next'));

    // Step 2: Back button says "← Indietro"
    expect(screen.getByTestId('campaign-setup-back')).toHaveTextContent(/Indietro/);
  });

  it('clicking Back on step 2 returns to step 1', async () => {
    const user = userEvent.setup();
    wrap(
      <CampaignSetupDrawer gameId="g1" gameTitle="Nanolith" open={true} onOpenChange={() => {}} />
    );

    // Advance to step 2
    const titleInput = screen.getByTestId('campaign-setup-title');
    await user.clear(titleInput);
    await user.type(titleInput, 'Test campaign');
    await user.click(screen.getByTestId('campaign-setup-next'));

    // Confirm we are on step 2 (title input not visible)
    expect(screen.queryByTestId('campaign-setup-title')).not.toBeInTheDocument();

    // Go back
    await user.click(screen.getByTestId('campaign-setup-back'));

    // We should be back on step 1
    expect(screen.getByTestId('campaign-setup-title')).toBeInTheDocument();
  });

  it('submit success: calls createCampaign and navigates', async () => {
    vi.mocked(client.createCampaign).mockResolvedValueOnce({
      id: 'c1',
      gameRefId: 'g1',
      gameRefKind: 0,
      ownerUserId: 'u',
      title: 'Test campaign',
      currentParagraph: 0,
      history: [],
      lastReadAt: '2026-06-02T00:00:00Z',
      createdAt: '2026-06-02T00:00:00Z',
      updatedAt: '2026-06-02T00:00:00Z',
    } as never);

    const user = userEvent.setup();
    wrap(
      <CampaignSetupDrawer gameId="g1" gameTitle="Nanolith" open={true} onOpenChange={() => {}} />
    );

    const titleInput = screen.getByTestId('campaign-setup-title');
    await user.clear(titleInput);
    await user.type(titleInput, 'Test campaign');

    // Step 1 → 2 → 3
    await user.click(screen.getByTestId('campaign-setup-next'));
    await user.click(screen.getByTestId('campaign-setup-next'));

    await user.click(screen.getByTestId('campaign-setup-submit'));

    // Payload now carries the real roster (#2917). The owner is the Host and is
    // auto-seeded server-side, so guestNames excludes the owner ("Owner") and
    // contains only the preset guests.
    await waitFor(() =>
      expect(client.createCampaign).toHaveBeenCalledWith({
        gameId: 'g1',
        title: 'Test campaign',
        guestNames: ['Marco', 'Giulia', 'Luca'],
      })
    );
    const payload = vi.mocked(client.createCampaign).mock.calls[0][0];
    expect(payload.guestNames).not.toContain('Owner');
    await waitFor(() => expect(pushSpy).toHaveBeenCalledWith('/library/g1/play/c1'));
  });

  it('submit error: shows error message', async () => {
    vi.mocked(client.createCampaign).mockRejectedValueOnce(new Error('Boom failure'));

    const user = userEvent.setup();
    wrap(
      <CampaignSetupDrawer gameId="g1" gameTitle="Nanolith" open={true} onOpenChange={() => {}} />
    );

    const titleInput = screen.getByTestId('campaign-setup-title');
    await user.clear(titleInput);
    await user.type(titleInput, 'Test campaign');

    await user.click(screen.getByTestId('campaign-setup-next'));
    await user.click(screen.getByTestId('campaign-setup-next'));
    await user.click(screen.getByTestId('campaign-setup-submit'));

    await waitFor(() => expect(screen.getByText(/Boom failure/)).toBeInTheDocument());
  });

  // #5367: la campagna crea una partita, quindi passa dalla quota delle partite. Oltre la quota il server risponde 400
  // `quota_exceeded`, con un messaggio in inglese che offre un piano (#5286: niente offerte d'acquisto). Il client vero,
  // sopra un `fetch` finto: il passo 3 dice una frase sua, senza piani e senza il corpo della risposta.
  it('submit oltre la quota (400 quota_exceeded): la frase della quota, senza piani né JSON', async () => {
    const actual = await vi.importActual<typeof client>('@/lib/api/gamebook-campaigns');
    vi.mocked(client.createCampaign).mockImplementationOnce(actual.createCampaign);
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(
        new Response(
          JSON.stringify({
            error: 'quota_exceeded',
            message:
              'Concurrent session limit reached (3 sessions for Free tier). Close an active session or upgrade your subscription.',
            correlationId: 'trace-1',
          }),
          { status: 400, headers: { 'Content-Type': 'application/json' } }
        )
      )
    );
    try {
      const user = userEvent.setup();
      wrap(
        <CampaignSetupDrawer gameId="g1" gameTitle="Nanolith" open={true} onOpenChange={() => {}} />
      );

      const titleInput = screen.getByTestId('campaign-setup-title');
      await user.clear(titleInput);
      await user.type(titleInput, 'Test campaign');
      await user.click(screen.getByTestId('campaign-setup-next'));
      await user.click(screen.getByTestId('campaign-setup-next'));
      await user.click(screen.getByTestId('campaign-setup-submit'));

      expect(
        await screen.findByText(
          "Hai raggiunto il limite di partite in corso. Chiudine una per iniziarne un'altra."
        )
      ).toBeInTheDocument();
      const step = screen.getByTestId('campaign-setup-step-content');
      expect(step).not.toHaveTextContent(/upgrade/i);
      expect(step).not.toHaveTextContent(/piani/i);
      expect(step).not.toHaveTextContent('{');
      expect(pushSpy).not.toHaveBeenCalled();
    } finally {
      vi.unstubAllGlobals();
    }
  });

  it('submit pending: button text changes to "Creazione…" and disables', async () => {
    // Never-resolving promise — keeps mutation in pending state
    vi.mocked(client.createCampaign).mockImplementationOnce(() => new Promise(() => {}));

    const user = userEvent.setup();
    wrap(
      <CampaignSetupDrawer gameId="g1" gameTitle="Nanolith" open={true} onOpenChange={() => {}} />
    );

    const titleInput = screen.getByTestId('campaign-setup-title');
    await user.clear(titleInput);
    await user.type(titleInput, 'Test campaign');

    await user.click(screen.getByTestId('campaign-setup-next'));
    await user.click(screen.getByTestId('campaign-setup-next'));
    await user.click(screen.getByTestId('campaign-setup-submit'));

    await waitFor(() =>
      expect(screen.getByTestId('campaign-setup-submit')).toHaveTextContent(/Creazione/)
    );
    expect(screen.getByTestId('campaign-setup-submit')).toBeDisabled();
  });
});

// ─── Focus Management (#1554) ─────────────────────────────────────────────────

describe('CampaignSetupDrawer — Focus management (#1554)', () => {
  it('does NOT move focus on initial mount (preserves autoFocus on title input)', async () => {
    wrap(
      <CampaignSetupDrawer gameId="g1" gameTitle="Nanolith" open={true} onOpenChange={() => {}} />
    );
    // The title input has autoFocus and should retain focus on first render.
    // If the useEffect([step]) fires on initial mount, focus would jump to the
    // step container (tabIndex=-1) instead — that's the regression we guard against.
    const titleInput = await screen.findByTestId('campaign-setup-title');
    await waitFor(() => {
      expect(document.activeElement).toBe(titleInput);
    });
  });

  it('step 1 → 2: focus moves into step 2 region after Next click', async () => {
    const user = userEvent.setup();
    wrap(
      <CampaignSetupDrawer gameId="g1" gameTitle="Nanolith" open={true} onOpenChange={() => {}} />
    );

    const titleInput = screen.getByTestId('campaign-setup-title');
    await user.clear(titleInput);
    await user.type(titleInput, 'Test campaign');

    const nextBtn = screen.getByTestId('campaign-setup-next');
    await user.click(nextBtn);

    // Focus must have moved away from the Next button, into the step content
    // container — and not vacuously passed by landing on document.body.
    const stepContent = await screen.findByTestId('campaign-setup-step-content');
    await waitFor(() => {
      expect(document.activeElement).not.toBe(nextBtn);
      expect(document.activeElement).not.toBe(document.body);
      expect(
        stepContent.contains(document.activeElement) || document.activeElement === stepContent
      ).toBe(true);
    });
  });

  it('step 2 → 3: focus moves into step 3 region after Next click', async () => {
    const user = userEvent.setup();
    wrap(
      <CampaignSetupDrawer gameId="g1" gameTitle="Nanolith" open={true} onOpenChange={() => {}} />
    );

    const titleInput = screen.getByTestId('campaign-setup-title');
    await user.clear(titleInput);
    await user.type(titleInput, 'Test campaign');

    // Advance to step 2
    await user.click(screen.getByTestId('campaign-setup-next'));

    // Advance to step 3
    const nextBtn = screen.getByTestId('campaign-setup-next');
    await user.click(nextBtn);

    // Focus must have moved away from the Next button, into the step content
    // container — and not vacuously passed by landing on document.body.
    const stepContent = await screen.findByTestId('campaign-setup-step-content');
    await waitFor(() => {
      expect(document.activeElement).not.toBe(nextBtn);
      expect(document.activeElement).not.toBe(document.body);
      expect(
        stepContent.contains(document.activeElement) || document.activeElement === stepContent
      ).toBe(true);
    });
  });

  it('step 3 → 2 (back): focus moves into step 2 region after Back click', async () => {
    const user = userEvent.setup();
    wrap(
      <CampaignSetupDrawer gameId="g1" gameTitle="Nanolith" open={true} onOpenChange={() => {}} />
    );

    const titleInput = screen.getByTestId('campaign-setup-title');
    await user.clear(titleInput);
    await user.type(titleInput, 'Test campaign');

    // Advance to step 3
    await user.click(screen.getByTestId('campaign-setup-next'));
    await user.click(screen.getByTestId('campaign-setup-next'));

    // Go back to step 2
    const backBtn = screen.getByTestId('campaign-setup-back');
    await user.click(backBtn);

    // Focus must have moved away from the Back button, into the step content
    // container — and not vacuously passed by landing on document.body.
    const stepContent = await screen.findByTestId('campaign-setup-step-content');
    await waitFor(() => {
      expect(document.activeElement).not.toBe(backBtn);
      expect(document.activeElement).not.toBe(document.body);
      expect(
        stepContent.contains(document.activeElement) || document.activeElement === stepContent
      ).toBe(true);
    });
  });

  it('modal-trap regression: focus stays inside the drawer after step change', async () => {
    const user = userEvent.setup();
    wrap(
      <CampaignSetupDrawer gameId="g1" gameTitle="Nanolith" open={true} onOpenChange={() => {}} />
    );

    const titleInput = screen.getByTestId('campaign-setup-title');
    await user.clear(titleInput);
    await user.type(titleInput, 'Test campaign');

    await user.click(screen.getByTestId('campaign-setup-next'));

    // After step change, focus must remain inside the drawer
    await waitFor(() => {
      const drawer = screen.getByTestId('campaign-setup-drawer');
      expect(drawer.contains(document.activeElement)).toBe(true);
    });
  });
});
