/**
 * PdfPageCanvas: il documento e la pagina di react-pdf, senza la barra del visore (#5367, C13, D7).
 *
 * Chi lo monta (il visore e la pagina del manuale nella chat) decide pagina e scala; qui si prova solo ciò che il
 * canvas passa a react-pdf e ciò che restituisce: quante pagine ha il documento, l'errore, la misura della pagina.
 */
import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

vi.mock('react-pdf', () => ({
  Document: ({ children, onLoadSuccess, onLoadError }: any) => (
    <div data-testid="pdf-document">
      <button type="button" onClick={() => onLoadSuccess({ numPages: 12 })}>
        documento letto
      </button>
      <button type="button" onClick={() => onLoadError(new Error('PDF corrotto'))}>
        documento rotto
      </button>
      {children}
    </div>
  ),
  Page: ({
    pageNumber,
    scale,
    renderTextLayer,
    customTextRenderer,
    onRenderTextLayerSuccess,
    onLoadSuccess,
    loading,
    children,
  }: any) => (
    <div
      data-testid="pdf-page"
      data-page-number={pageNumber}
      data-scale={scale}
      data-loading={loading === null ? 'none' : String(loading)}
      data-render-text-layer={String(!!renderTextLayer)}
      data-custom-text={customTextRenderer ? customTextRenderer({ str: 'ciao' }) : 'none'}
    >
      <button type="button" onClick={() => onRenderTextLayerSuccess?.()}>
        strato di testo reso
      </button>
      <button
        type="button"
        onClick={() =>
          // La misura a scala 1 sta in `originalWidth`/`originalHeight`; `width`/`height` seguono la scala.
          onLoadSuccess?.({ width: 892.5, height: 1263, originalWidth: 595, originalHeight: 842 })
        }
      >
        pagina letta
      </button>
      {children}
    </div>
  ),
  pdfjs: { GlobalWorkerOptions: { workerSrc: '' } },
}));

import { PdfPageCanvas, type PdfPageCanvasProps } from '../PdfInlineViewer';

const FILE = new Blob(['%PDF'], { type: 'application/pdf' });

function renderCanvas(props: Partial<PdfPageCanvasProps> = {}) {
  const onDocumentLoad = vi.fn();
  const onDocumentError = vi.fn();
  render(
    <PdfPageCanvas
      file={FILE}
      pageNumber={14}
      scale={1.5}
      onDocumentLoad={onDocumentLoad}
      onDocumentError={onDocumentError}
      {...props}
    />
  );
  return { onDocumentLoad, onDocumentError };
}

describe('PdfPageCanvas', () => {
  it('rende la pagina chiesta alla scala chiesta, senza strato di testo', async () => {
    renderCanvas();

    const page = await screen.findByTestId('pdf-page');
    expect(page).toHaveAttribute('data-page-number', '14');
    expect(page).toHaveAttribute('data-scale', '1.5');
    // Lo strato di testo è spento di default: la pagina è un'immagine, non testo selezionabile.
    expect(page).toHaveAttribute('data-render-text-layer', 'false');
  });

  it('cambiando pagina non mostra il «Loading page…» di react-pdf, in inglese', async () => {
    renderCanvas();

    // Fra una pagina e l'altra react-pdf mostra `loading`: di default un testo suo. La pagina del manuale ha i suoi testi.
    expect(await screen.findByTestId('pdf-page')).toHaveAttribute('data-loading', 'none');
  });

  it('onDocumentLoad dice quante pagine ha il documento', async () => {
    const { onDocumentLoad } = renderCanvas();

    fireEvent.click(await screen.findByRole('button', { name: 'documento letto' }));

    expect(onDocumentLoad).toHaveBeenCalledExactlyOnceWith(12);
  });

  it('onDocumentError passa l’errore di lettura del PDF', async () => {
    const { onDocumentError } = renderCanvas();

    fireEvent.click(await screen.findByRole('button', { name: 'documento rotto' }));

    expect(onDocumentError).toHaveBeenCalledTimes(1);
    expect(onDocumentError.mock.calls[0][0]).toBeInstanceOf(Error);
    expect(onDocumentError.mock.calls[0][0].message).toBe('PDF corrotto');
  });

  it('onPageSize dà la misura della pagina a scala 1, non quella già scalata', async () => {
    const onPageSize = vi.fn();
    renderCanvas({ onPageSize });

    fireEvent.click(await screen.findByRole('button', { name: 'pagina letta' }));

    // Chi calcola la scala per far entrare la pagina parte da qui: con la misura già scalata la ricalcolerebbe a ogni zoom.
    expect(onPageSize).toHaveBeenCalledExactlyOnceWith({ width: 595, height: 842 });
  });

  it('senza onPageSize leggere la pagina non fa niente', async () => {
    renderCanvas();

    fireEvent.click(await screen.findByRole('button', { name: 'pagina letta' }));

    expect(screen.getByTestId('pdf-page')).toBeInTheDocument();
  });

  it('strato di testo, rendering delle righe e callback arrivano alla pagina', async () => {
    const onRenderTextLayerSuccess = vi.fn();
    renderCanvas({
      renderTextLayer: true,
      customTextRenderer: ({ str }) => `<mark>${str}</mark>`,
      onRenderTextLayerSuccess,
    });

    const page = await screen.findByTestId('pdf-page');
    expect(page).toHaveAttribute('data-render-text-layer', 'true');
    expect(page).toHaveAttribute('data-custom-text', '<mark>ciao</mark>');
    fireEvent.click(screen.getByRole('button', { name: 'strato di testo reso' }));
    expect(onRenderTextLayerSuccess).toHaveBeenCalledTimes(1);
  });

  it('i figli stanno dentro la pagina', async () => {
    renderCanvas({ children: <span data-testid="overlay">sopra</span> });

    const page = await screen.findByTestId('pdf-page');
    expect(page).toContainElement(screen.getByTestId('overlay'));
  });
});
