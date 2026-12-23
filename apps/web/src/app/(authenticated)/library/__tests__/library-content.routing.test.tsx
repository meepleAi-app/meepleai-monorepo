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

  // #5487: the Suspense fallback of the page is no longer here; it is LibraryHomeSkeleton, and
  // library-skeletons.test.tsx proves it is the reading state of LibraryHome.
});
