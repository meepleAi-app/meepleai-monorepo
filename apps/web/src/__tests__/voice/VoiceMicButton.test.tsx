import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import { VoiceMicButton } from '@/components/chat-unified/VoiceMicButton';
import type { VoiceRecognitionState } from '@/lib/voice/types';

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

function renderButton(
  overrides: Partial<{
    state: VoiceRecognitionState;
    onTap: () => void;
    disabled: boolean;
    size: 'sm' | 'md' | 'lg' | 'touch';
  }> = {}
) {
  const props = {
    state: 'idle' as VoiceRecognitionState,
    onTap: vi.fn(),
    ...overrides,
  };
  const result = render(<VoiceMicButton {...props} />);
  return { ...result, onTap: props.onTap };
}

// ---------------------------------------------------------------------------
// Tests
// ---------------------------------------------------------------------------

describe('VoiceMicButton', () => {
  // ------------------------------------------------------------------
  // data-testid per state
  // ------------------------------------------------------------------
  describe('data-testid', () => {
    const states: VoiceRecognitionState[] = [
      'idle',
      'requesting',
      'listening',
      'processing',
      'error',
    ];

    it.each(states)('renders data-testid="voice-mic-%s" for state=%s', state => {
      renderButton({ state });
      expect(screen.getByTestId(`voice-mic-${state}`)).toBeInTheDocument();
    });

    it('renders data-testid="voice-mic-disabled" when disabled', () => {
      renderButton({ state: 'idle', disabled: true });
      expect(screen.getByTestId('voice-mic-disabled')).toBeInTheDocument();
    });
  });

  // ------------------------------------------------------------------
  // Click behavior
  // ------------------------------------------------------------------
  describe('click behavior', () => {
    it('calls onTap when clicked', () => {
      const { onTap } = renderButton({ state: 'idle' });
      fireEvent.click(screen.getByRole('button'));
      expect(onTap).toHaveBeenCalledOnce();
    });

    it('does not call onTap when disabled', () => {
      const { onTap } = renderButton({ state: 'idle', disabled: true });
      fireEvent.click(screen.getByRole('button'));
      expect(onTap).not.toHaveBeenCalled();
    });

    it('button element has disabled attribute when disabled', () => {
      renderButton({ state: 'idle', disabled: true });
      expect(screen.getByRole('button')).toBeDisabled();
    });
  });

  // ------------------------------------------------------------------
  // aria-label per state (#5367, C15: le etichette sono in italiano)
  // ------------------------------------------------------------------
  describe('aria-label', () => {
    it('le etichette sono in italiano', () => {
      const attese: Array<[VoiceRecognitionState, string]> = [
        ['idle', 'Detta la domanda'],
        ['requesting', 'Chiedo il microfono…'],
        ['listening', 'Ferma la dettatura'],
        ['processing', 'Sto trascrivendo…'],
        ['error', 'Dettatura non riuscita: tocca per riprovare'],
      ];
      for (const [state, label] of attese) {
        const { unmount } = renderButton({ state });
        expect(screen.getByRole('button')).toHaveAttribute('aria-label', label);
        unmount();
      }
    });

    // Il nome del mockup approvato (page-game-chat.html, il microfono spento in state-04 e state-07): lo stato spento lo
    // dice `disabled`, non il nome.
    it('da spento dice ancora «Detta la domanda»', () => {
      renderButton({ state: 'idle', disabled: true });
      expect(screen.getByRole('button')).toHaveAttribute('aria-label', 'Detta la domanda');
      expect(screen.getByRole('button')).toBeDisabled();
    });
  });

  // ------------------------------------------------------------------
  // Misura e token (#5367, C15)
  // ------------------------------------------------------------------
  describe('misura e token', () => {
    it('size touch è un bersaglio da 44 px', () => {
      renderButton({ state: 'idle', size: 'touch' });
      expect(screen.getByRole('button')).toHaveClass('h-11', 'w-11');
    });

    it('senza size resta da 40 px', () => {
      renderButton({ state: 'idle' });
      expect(screen.getByRole('button')).toHaveClass('h-10', 'w-10');
    });

    it('in ascolto usa i token foreground/background, non un rosso fisso', () => {
      renderButton({ state: 'listening' });
      const button = screen.getByRole('button');
      expect(button).toHaveClass('bg-foreground', 'text-background');
      expect(button.className).not.toMatch(/red-/);
    });

    // #5133: il rosso del testo è il token del testo, leggibile anche nel tema scuro; quello del fondo no.
    it('in errore il testo è text-destructive-text, non un rosso fisso', () => {
      renderButton({ state: 'error' });
      const button = screen.getByRole('button');
      expect(button).toHaveClass('text-destructive-text');
      expect(button.className).not.toMatch(/red-/);
    });
  });

  // ------------------------------------------------------------------
  // Listening pulse animation
  // ------------------------------------------------------------------
  describe('listening state', () => {
    it('renders pulse animation overlay when listening', () => {
      renderButton({ state: 'listening' });
      const button = screen.getByTestId('voice-mic-listening');
      const pulseSpan = button.querySelector(
        '[aria-hidden="true"].motion-safe\\:animate-voice-pulse'
      );
      expect(pulseSpan).toBeInTheDocument();
    });

    it('does not render pulse animation when idle', () => {
      renderButton({ state: 'idle' });
      const button = screen.getByTestId('voice-mic-idle');
      const pulseSpan = button.querySelector('.motion-safe\\:animate-voice-pulse');
      expect(pulseSpan).not.toBeInTheDocument();
    });

    it('sets aria-pressed=true when listening', () => {
      renderButton({ state: 'listening' });
      expect(screen.getByRole('button')).toHaveAttribute('aria-pressed', 'true');
    });

    it('sets aria-pressed=false when not listening', () => {
      renderButton({ state: 'idle' });
      expect(screen.getByRole('button')).toHaveAttribute('aria-pressed', 'false');
    });
  });

  // ------------------------------------------------------------------
  // Keyboard interaction
  // ------------------------------------------------------------------
  describe('keyboard interaction', () => {
    it('calls onTap on Enter key', () => {
      const { onTap } = renderButton({ state: 'idle' });
      fireEvent.keyDown(screen.getByRole('button'), { key: 'Enter' });
      expect(onTap).toHaveBeenCalledOnce();
    });

    it('calls onTap on Space key', () => {
      const { onTap } = renderButton({ state: 'idle' });
      fireEvent.keyDown(screen.getByRole('button'), { key: ' ' });
      expect(onTap).toHaveBeenCalledOnce();
    });

    it('does not call onTap on Enter when disabled', () => {
      const { onTap } = renderButton({ state: 'idle', disabled: true });
      fireEvent.keyDown(screen.getByRole('button'), { key: 'Enter' });
      expect(onTap).not.toHaveBeenCalled();
    });
  });
});
