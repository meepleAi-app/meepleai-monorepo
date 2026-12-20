import { render, screen } from '@testing-library/react';
import { describe, it, expect, vi, afterEach } from 'vitest';

// Mock the LibraryHome page so we don't pull in its downstream deps
vi.mock('@/components/features/library-home', () => ({
  LibraryHome: () => <div data-testid="library-home">Library Home</div>,
}));

vi.mock('../AddGameDrawer', () => ({
  AddGameDrawerController: () => null,
}));

describe('LibraryContent', () => {
  afterEach(() => {
    vi.clearAllMocks();
    vi.resetModules();
  });

  it('renders LibraryHome as the sole canonical content', async () => {
    vi.resetModules();
    const mod = await import('../_content');
    render(<mod.LibraryContent />);
    expect(screen.getByTestId('library-home')).toBeInTheDocument();
  });

  it('exposes a LibraryLoadingSkeleton for the Suspense fallback', async () => {
    vi.resetModules();
    const mod = await import('../_content');
    const { container } = render(<mod.LibraryLoadingSkeleton />);
    // The skeleton is a set of animated placeholder divs; we just verify it renders.
    expect(container.firstChild).toBeTruthy();
  });
});
