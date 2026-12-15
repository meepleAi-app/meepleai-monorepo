/**
 * @vitest-environment jsdom
 *
 * ChatComposer — il campo della domanda (#5367, tappa 3 di #5297, compito C15). Mockup approvato:
 * admin-mockups/design_files/page-game-chat.html (state-02/03 il campo pronto, la scelta dello stile e la dettatura;
 * state-04 la risposta in arrivo con «Ferma»; state-07 la quota esaurita).
 *
 * Il riconoscimento vocale è finto (`useVoiceInput`): qui si prova cosa il campo ne fa, non il browser. Il menu
 * dello stile, il pulsante di invio e il microfono sono quelli veri.
 */

import { useState } from 'react';

import { act, fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import type { UseVoiceInputOptions } from '@/hooks/useVoiceInput';
import type { VoiceRecognitionState } from '@/lib/voice/types';
import { useVoicePreferencesStore } from '@/stores/voice/store';

import {
  ChatComposer,
  QUESTION_MAX_LENGTH,
  type ChatComposerProps,
  type ComposerState,
} from '../ChatComposer';

const voice = vi.hoisted(() => ({
  options: null as UseVoiceInputOptions | null,
  state: 'idle' as VoiceRecognitionState,
  interimText: '',
  isSupported: true,
  startListening: vi.fn(),
  stopListening: vi.fn(),
  cancelListening: vi.fn(),
}));

vi.mock('@/hooks/useVoiceInput', () => ({
  useVoiceInput: (options: UseVoiceInputOptions) => {
    voice.options = options;
    return {
      state: voice.state,
      interimText: voice.interimText,
      finalText: '',
      startListening: voice.startListening,
      stopListening: voice.stopListening,
      cancelListening: voice.cancelListening,
      isSupported: voice.isSupported,
      error: null,
      clearError: vi.fn(),
    };
  },
}));

beforeEach(() => {
  voice.options = null;
  voice.state = 'idle';
  voice.interimText = '';
  voice.isSupported = true;
  voice.startListening.mockClear();
  voice.stopListening.mockClear();
  voice.cancelListening.mockClear();
  useVoicePreferencesStore.getState().reset();
});

function makeProps(overrides: Partial<ChatComposerProps> = {}): ChatComposerProps {
  return {
    value: '',
    onChange: vi.fn(),
    onSend: vi.fn(),
    onStop: vi.fn(),
    state: 'ready',
    quotaResetsAt: null,
    intent: 'auto',
    onIntentChange: vi.fn(),
    intentPending: false,
    ...overrides,
  };
}

/** Il campo con il suo stato vero, perché si digiti davvero: `value` e `onChange` sono quelli di un genitore. */
function TypingComposer(props: Partial<ChatComposerProps>) {
  const [value, setValue] = useState(props.value ?? '');
  return <ChatComposer {...makeProps(props)} value={value} onChange={setValue} />;
}

const field = () => screen.getByRole('textbox', { name: 'La tua domanda' });
const sendButton = () => screen.queryByRole('button', { name: 'Invia la domanda' });

describe('ChatComposer — pronto', () => {
  it('il campo si chiama «La tua domanda» e invita «Chiedi una regola…»', () => {
    render(<ChatComposer {...makeProps()} />);
    expect(field()).toHaveAttribute('placeholder', 'Chiedi una regola…');
    expect(field()).toBeEnabled();
  });

  it('l’invio è spento finché il campo è vuoto o di soli spazi', () => {
    const { rerender } = render(<ChatComposer {...makeProps({ value: '' })} />);
    expect(sendButton()).toBeDisabled();

    rerender(<ChatComposer {...makeProps({ value: '   \n  ' })} />);
    expect(sendButton()).toBeDisabled();

    rerender(<ChatComposer {...makeProps({ value: 'Quante carte?' })} />);
    expect(sendButton()).toBeEnabled();
  });

  it('il pulsante manda la domanda ripulita', async () => {
    const props = makeProps({ value: '  Quante carte?  ' });
    render(<ChatComposer {...props} />);

    await userEvent.setup().click(sendButton()!);

    expect(props.onSend).toHaveBeenCalledTimes(1);
    expect(props.onSend).toHaveBeenCalledWith('Quante carte?');
  });

  it('Invio manda la domanda ripulita; Maiusc+Invio va a capo', async () => {
    const onSend = vi.fn();
    const user = userEvent.setup();
    render(<TypingComposer onSend={onSend} />);

    await user.type(field(), 'prima riga{Shift>}{Enter}{/Shift}seconda riga');
    expect(onSend).not.toHaveBeenCalled();
    expect(field()).toHaveValue('prima riga\nseconda riga');

    await user.type(field(), '  {Enter}');
    expect(onSend).toHaveBeenCalledTimes(1);
    expect(onSend).toHaveBeenCalledWith('prima riga\nseconda riga');
  });

  it('Invio con il campo vuoto non manda niente', async () => {
    const onSend = vi.fn();
    const user = userEvent.setup();
    render(<TypingComposer onSend={onSend} />);

    await user.type(field(), '   {Enter}');

    expect(onSend).not.toHaveBeenCalled();
  });

  it('durante la composizione (IME) l’Invio non invia', () => {
    const props = makeProps({ value: 'こんにちは' });
    render(<ChatComposer {...props} />);

    fireEvent.keyDown(field(), { key: 'Enter', isComposing: true });
    expect(props.onSend).not.toHaveBeenCalled();

    fireEvent.keyDown(field(), { key: 'Enter' });
    expect(props.onSend).toHaveBeenCalledWith('こんにちは');
  });

  it('il campo accetta al più 1000 caratteri', async () => {
    expect(QUESTION_MAX_LENGTH).toBe(1000);
    const user = userEvent.setup();
    render(<TypingComposer />);
    expect(field()).toHaveAttribute('maxlength', '1000');

    await user.click(field());
    await user.paste('a'.repeat(QUESTION_MAX_LENGTH + 50));

    expect((field() as HTMLTextAreaElement).value).toHaveLength(QUESTION_MAX_LENGTH);
  });
});

describe('ChatComposer — la risposta è in arrivo', () => {
  it('mentre risponde: «Ferma la risposta» al posto dell’invio, campo «Aspetta la risposta…» spento', () => {
    render(<ChatComposer {...makeProps({ state: 'answering' })} />);

    expect(screen.getByRole('button', { name: 'Ferma la risposta' })).toBeEnabled();
    expect(sendButton()).not.toBeInTheDocument();
    expect(field()).toBeDisabled();
    expect(field()).toHaveAttribute('placeholder', 'Aspetta la risposta…');
  });

  it('Ferma chiama onStop', async () => {
    const props = makeProps({ state: 'answering' });
    render(<ChatComposer {...props} />);

    await userEvent.setup().click(screen.getByRole('button', { name: 'Ferma la risposta' }));

    expect(props.onStop).toHaveBeenCalledTimes(1);
    expect(props.onSend).not.toHaveBeenCalled();
  });

  it('dopo Complete: niente Ferma, invio spento', () => {
    render(<ChatComposer {...makeProps({ state: 'finishing', value: 'Un’altra domanda' })} />);

    expect(screen.queryByRole('button', { name: 'Ferma la risposta' })).not.toBeInTheDocument();
    expect(sendButton()).toBeDisabled();
    expect(field()).toBeDisabled();
  });

  it('con la risposta in arrivo l’Invio non manda niente', () => {
    const props = makeProps({ state: 'answering', value: 'Un’altra domanda' });
    render(<ChatComposer {...props} />);

    fireEvent.keyDown(field(), { key: 'Enter' });

    expect(props.onSend).not.toHaveBeenCalled();
  });
});

describe('ChatComposer — quota e guasto', () => {
  it('quota: «Puoi chiedere di nuovo dalle 01:00», tutto spento', () => {
    render(<ChatComposer {...makeProps({ state: 'quota', quotaResetsAt: '01:00', value: 'Q' })} />);

    expect(field()).toBeDisabled();
    expect(field()).toHaveAttribute('placeholder', 'Puoi chiedere di nuovo dalle 01:00');
    expect(sendButton()).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Detta la domanda' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Stile: Auto' })).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Ferma la risposta' })).not.toBeInTheDocument();
  });

  it('quota senza un’ora: non inventa un orario', () => {
    render(<ChatComposer {...makeProps({ state: 'quota', quotaResetsAt: null })} />);

    expect(field()).toHaveAttribute('placeholder', 'Puoi chiedere di nuovo più tardi');
  });

  it('non disponibile: tutto spento, col segnaposto di sempre', () => {
    render(<ChatComposer {...makeProps({ state: 'unavailable', value: 'Q' })} />);

    expect(field()).toBeDisabled();
    expect(field()).toHaveAttribute('placeholder', 'Chiedi una regola…');
    expect(sendButton()).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Detta la domanda' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Stile: Auto' })).toBeDisabled();
  });
});

describe('ChatComposer — lo stile', () => {
  it('lo stile si legge «Stile: Auto»; la scelta passa a onIntentChange', async () => {
    const props = makeProps();
    const user = userEvent.setup();
    render(<ChatComposer {...props} />);

    await user.click(screen.getByRole('button', { name: 'Stile: Auto' }));
    await user.click(await screen.findByRole('menuitemradio', { name: /^Tutor/ }));

    expect(props.onIntentChange).toHaveBeenCalledTimes(1);
    expect(props.onIntentChange).toHaveBeenCalledWith('tutor');
  });

  it('il pulsante dice lo stile della conversazione', () => {
    render(<ChatComposer {...makeProps({ intent: 'secca' })} />);
    expect(screen.getByRole('button', { name: 'Stile: Risposta secca' })).toBeEnabled();
  });

  it('con il cambio in corso lo stile è spento', () => {
    render(<ChatComposer {...makeProps({ intentPending: true })} />);
    expect(screen.getByRole('button', { name: 'Stile: Auto' })).toBeDisabled();
  });

  it.each<ComposerState>(['answering', 'finishing', 'quota', 'unavailable'])(
    '%s: lo stile è spento',
    state => {
      render(<ChatComposer {...makeProps({ state })} />);
      expect(screen.getByRole('button', { name: 'Stile: Auto' })).toBeDisabled();
    }
  );
});

describe('ChatComposer — la dettatura', () => {
  it('la dettatura scrive nel campo e non invia, anche con autoSend nelle preferenze', () => {
    useVoicePreferencesStore.getState().setAutoSend(true);
    const props = makeProps();
    render(<ChatComposer {...props} />);

    act(() => voice.options!.onTranscript!('Ciao si può', 0.9));

    expect(props.onChange).toHaveBeenCalledTimes(1);
    expect(props.onChange).toHaveBeenCalledWith('Ciao si può');
    expect(props.onSend).not.toHaveBeenCalled();
  });

  it('la dettatura si accoda a ciò che c’è già, con uno spazio', () => {
    const props = makeProps({ value: 'Ciao  ' });
    render(<ChatComposer {...props} />);

    act(() => voice.options!.onTranscript!(' si può ', 0.9));

    expect(props.onChange).toHaveBeenCalledWith('Ciao si può');
  });

  it('due risultati nello stesso istante non si perdono', () => {
    const props = makeProps({ value: '' });
    render(<ChatComposer {...props} />);

    act(() => {
      voice.options!.onTranscript!('Ciao', 0.9);
      voice.options!.onTranscript!('si può', 0.9);
    });

    expect(props.onChange).toHaveBeenLastCalledWith('Ciao si può');
  });

  it('una dettatura vuota non cambia il campo', () => {
    const props = makeProps({ value: 'Ciao' });
    render(<ChatComposer {...props} />);

    act(() => voice.options!.onTranscript!('   ', 0.9));

    expect(props.onChange).not.toHaveBeenCalled();
  });

  it('la dettatura non porta il campo oltre i 1000 caratteri', () => {
    const props = makeProps({ value: 'a'.repeat(QUESTION_MAX_LENGTH - 3) });
    render(<ChatComposer {...props} />);

    act(() => voice.options!.onTranscript!('bbbbbbbb', 0.9));

    const scritto = vi.mocked(props.onChange).mock.calls[0][0];
    expect(scritto).toHaveLength(QUESTION_MAX_LENGTH);
    expect(scritto.startsWith('a'.repeat(QUESTION_MAX_LENGTH - 3))).toBe(true);
  });

  it('la lingua della dettatura viene dalle preferenze', () => {
    const { rerender } = render(<ChatComposer {...makeProps()} />);
    expect(voice.options?.language).toBe('it-IT');

    act(() => useVoicePreferencesStore.getState().setLanguage('en-US'));
    rerender(<ChatComposer {...makeProps()} />);

    expect(voice.options?.language).toBe('en-US');
  });

  it('il microfono avvia la dettatura', async () => {
    render(<ChatComposer {...makeProps()} />);

    await userEvent.setup().click(screen.getByRole('button', { name: 'Detta la domanda' }));

    expect(voice.startListening).toHaveBeenCalledTimes(1);
    expect(voice.stopListening).not.toHaveBeenCalled();
  });

  it('durante la dettatura: «Ti ascolto…» e «Ferma la dettatura»', async () => {
    voice.state = 'listening';
    voice.interimText = 'si può scambiare con la ban';
    render(<ChatComposer {...makeProps()} />);

    expect(screen.getByText('Ti ascolto…')).toBeInTheDocument();
    expect(screen.getByText('si può scambiare con la ban')).toBeInTheDocument();
    expect(sendButton()).toBeDisabled();

    await userEvent.setup().click(screen.getByRole('button', { name: 'Ferma la dettatura' }));
    expect(voice.stopListening).toHaveBeenCalledTimes(1);
    expect(voice.startListening).not.toHaveBeenCalled();
  });

  // Dopo «Ferma la dettatura» il microfono trascrive ancora: una domanda partita adesso perderebbe le ultime parole, e
  // la trascrizione arriverebbe dopo, in un campo già svuotato.
  it.each<VoiceRecognitionState>(['requesting', 'processing'])(
    'mentre la dettatura è in %s l’invio è spento, e Invio non manda',
    state => {
      voice.state = state;
      const props = makeProps({ value: 'Quante carte?' });
      render(<ChatComposer {...props} />);

      expect(sendButton()).toBeDisabled();
      fireEvent.keyDown(field(), { key: 'Enter' });
      expect(props.onSend).not.toHaveBeenCalled();
    }
  );

  it('durante la dettatura il testo già scritto resta in vista, con ciò che si sente', () => {
    voice.state = 'listening';
    voice.interimText = 'si può';
    render(<ChatComposer {...makeProps({ value: 'Ciao' })} />);

    expect(screen.getByText('Ciao si può')).toBeInTheDocument();
  });

  it('se la conversazione smette di essere pronta mentre detti, la dettatura si ferma', () => {
    voice.state = 'listening';
    const { rerender } = render(<ChatComposer {...makeProps()} />);
    expect(voice.stopListening).not.toHaveBeenCalled();

    rerender(<ChatComposer {...makeProps({ state: 'quota', quotaResetsAt: '01:00' })} />);

    expect(voice.stopListening).toHaveBeenCalled();
  });

  it('senza riconoscimento vocale il microfono non c’è', () => {
    voice.isSupported = false;
    render(<ChatComposer {...makeProps()} />);

    expect(screen.queryByRole('button', { name: /dettatura|detta la domanda/i })).toBeNull();
    // il resto del campo c'è
    expect(field()).toBeEnabled();
    expect(screen.getByRole('button', { name: 'Stile: Auto' })).toBeEnabled();
  });
});
