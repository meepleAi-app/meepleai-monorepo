/**
 * Le domande suggerite della chat del gioco (#5367, tappa 3 di #5297, compito C10, D10).
 *
 * Stanno nella chat vuota (mockup state-02, state-09) e, dopo NO_RESULTS, sotto «Prova a chiedere» (state-08). Sono
 * le stesse per un gioco del catalogo e per uno privato: tre modelli col nome del gioco, poi due frasi fisse.
 *
 * Non vengono dal server né dal manuale. Le domande del job notturno sono modelli fissi sul solo titolo
 * (`KbSuggestedQuestionsJob`), non una lettura del regolamento, e per decisione dell'utente del 2026-12-14 non sono una
 * fonte (A-12). Quelle ricavate davvero dal manuale sono #5376.
 */

const GAME_PLACEHOLDER = '{game}';

/** Il nome che sta al posto di un titolo vuoto, perché la frase si legga ancora. */
const UNNAMED_GAME = 'questo gioco';

/** Le domande col nome del gioco. */
export const QUESTION_TEMPLATES: readonly string[] = [
  'Come si prepara una partita a {game}?',
  'Come si vince a {game}?',
  'Quando finisce una partita a {game}?',
];

/** Le frasi che valgono per ogni gioco, senza il nome. */
export const FIXED_QUESTIONS: readonly string[] = [
  'Spiegami un turno in breve',
  'Cosa succede in caso di pareggio?',
];

/** Quante domande d'avvio restano dopo NO_RESULTS, sotto «Prova a chiedere». */
const NO_RESULTS_COUNT = 2;

/**
 * Le domande della chat vuota: i modelli col nome del gioco, poi le frasi fisse, senza tagli. Il tetto di cinque di D10
 * è la somma delle due costanti.
 *
 * Il nome entra con una funzione di sostituzione e non con una stringa: un titolo con `$&` o `$$` verrebbe letto come
 * un modello di sostituzione e il testo ne uscirebbe guasto (#3226, stesso accorgimento di `buildWelcomeMessage`).
 */
export function startingQuestions(gameTitle: string): string[] {
  const name = gameTitle.trim() || UNNAMED_GAME;
  const withTitle = QUESTION_TEMPLATES.map(template =>
    template.replace(GAME_PLACEHOLDER, () => name)
  );
  return [...withTitle, ...FIXED_QUESTIONS];
}

/** Le domande di «Prova a chiedere» dopo NO_RESULTS: le prime due d'avvio. */
export function noResultsQuestions(gameTitle: string): string[] {
  return startingQuestions(gameTitle).slice(0, NO_RESULTS_COUNT);
}
