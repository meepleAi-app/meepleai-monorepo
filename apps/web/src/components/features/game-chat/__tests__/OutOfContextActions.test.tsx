import { render, screen, fireEvent } from '@testing-library/react';
import { describe, it, expect, vi } from 'vitest';
import { OutOfContextActions } from '../OutOfContextActions';

describe('OutOfContextActions', () => {
  it('renders all action pills with icons', () => {
    render(
      <OutOfContextActions
        actions={[
          { kind: 'switch-game', label: 'Cambia gioco', href: '/library' },
          { kind: 'stay', label: 'Resta su Wingspan', onClick: vi.fn() },
        ]}
      />
    );
    expect(screen.getByRole('link', { name: /Cambia gioco/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Resta su Wingspan/ })).toBeInTheDocument();
  });

  // #5300: «Cambia gioco» porta da qualche parte, e lo fa come un link.
  it('an action with href is a link to it', () => {
    render(
      <OutOfContextActions actions={[{ kind: 'switch-game', label: 'A', href: '/library' }]} />
    );
    expect(screen.getByRole('link', { name: /A/ })).toHaveAttribute('href', '/library');
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });

  it('calls correct onClick when each action clicked', () => {
    const a = vi.fn();
    const c = vi.fn();
    render(
      <OutOfContextActions
        actions={[
          { kind: 'stay', label: 'A', onClick: a },
          { kind: 'stay', label: 'C', onClick: c },
        ]}
      />
    );
    fireEvent.click(screen.getByRole('button', { name: /A/ }));
    expect(a).toHaveBeenCalledOnce();
    expect(c).not.toHaveBeenCalled();
  });

  it('renders nothing when actions empty', () => {
    const { container } = render(<OutOfContextActions actions={[]} />);
    expect(container.firstChild).toBeNull();
  });
});
