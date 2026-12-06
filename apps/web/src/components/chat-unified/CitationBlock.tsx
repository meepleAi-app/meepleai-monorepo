'use client';

import React, { useState } from 'react';

import { FileText, ExternalLink, ChevronDown, ChevronUp } from 'lucide-react';

import { citedPage, pdfDownloadHref } from '@/lib/citations/citedPage';
import { cn } from '@/lib/utils';

interface SnippetData {
  text: string;
  source: string;
  /** `null`/absent when the server could not vouch for a page (#4819). */
  page?: number | null;
  line: number;
  score: number;
}

interface CitationBlockProps {
  /** Every source of the answer: since #4202 (D1) they live only here, none inside its text. */
  snippets: SnippetData[];
}

function extractPdfId(source: string): string {
  return source.startsWith('PDF:') ? source.slice(4) : source;
}

export function CitationBlock({ snippets }: CitationBlockProps) {
  const [expanded, setExpanded] = useState<number | null>(null);

  if (snippets.length === 0) return null;

  return (
    <div className="mt-3 flex flex-wrap gap-2" data-testid="citation-block">
      {snippets.map((snippet, index) => {
        const pdfId = extractPdfId(snippet.source);
        const page = citedPage(snippet.page);
        const isExpanded = expanded === index;

        return (
          // Issue #4120 — hook stabile per "una citazione". Il bottone sotto porta
          // `citation-chip-${i}`, che indirizza UNA chip specifica e non serve a contarle; questo
          // wrapper e` il contenitore per-citazione, quindi e` il selettore giusto per
          // `[data-testid="citation"]` — la forma che `e2e/document-source-filtering.spec.ts`
          // cercava da sempre senza trovarla. Additivo: nessun id esistente viene rimosso.
          <div key={index} data-testid="citation" className="flex flex-col">
            <div className="flex items-center gap-1">
              <button
                onClick={() => setExpanded(isExpanded ? null : index)}
                className={cn(
                  'inline-flex items-center gap-1.5 px-3 py-1.5 rounded-full text-xs font-nunito font-medium transition-all',
                  'border border-amber-500/30 hover:border-amber-500/60',
                  isExpanded
                    ? 'bg-amber-500/15 text-amber-800 dark:text-amber-300'
                    : 'bg-amber-500/5 text-amber-800 dark:text-amber-400 hover:bg-amber-500/10 hover:text-amber-900'
                )}
                data-testid={`citation-chip-${index}`}
              >
                <FileText className="h-3 w-3" />
                {page === null ? `Fonte ${index + 1}` : `Pagina ${page}`}
                {isExpanded ? (
                  <ChevronUp className="h-3 w-3" />
                ) : (
                  <ChevronDown className="h-3 w-3" />
                )}
              </button>
              <a
                href={pdfDownloadHref(pdfId, page)}
                target="_blank"
                rel="noopener noreferrer"
                className="text-amber-800 hover:text-amber-900 dark:text-amber-400"
                title={page === null ? 'Apri PDF' : `Apri PDF — Pagina ${page}`}
                data-testid={`citation-pdf-link-${index}`}
              >
                <ExternalLink className="h-3 w-3" />
              </a>
            </div>
            {isExpanded && (
              <div
                className="mt-1.5 p-3 rounded-lg bg-amber-500/5 border border-amber-500/20 text-sm max-w-md"
                data-testid={`citation-expanded-${index}`}
              >
                <p className="text-muted-foreground font-nunito whitespace-pre-wrap">
                  {snippet.text}
                </p>
              </div>
            )}
          </div>
        );
      })}
    </div>
  );
}
