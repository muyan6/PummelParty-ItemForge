import type { KeyboardEvent as ReactKeyboardEvent } from 'react';

function focusableElements(dialog: HTMLDialogElement): HTMLElement[] {
  return Array.from(dialog.querySelectorAll<HTMLElement>(
    'a[href], button, input, select, textarea, [tabindex]'
  )).filter((element) =>
    element.tabIndex >= 0 &&
    !element.matches(':disabled, [hidden], [inert]') &&
    !element.closest('[inert], [hidden]') &&
    element.getClientRects().length > 0 &&
    getComputedStyle(element).visibility !== 'hidden'
  );
}

function moveFocus(dialog: HTMLDialogElement, event: Pick<KeyboardEvent, 'shiftKey' | 'preventDefault'>): void {
  const focusable = focusableElements(dialog);
  if (focusable.length === 0) {
    event.preventDefault();
    dialog.focus();
    return;
  }
  const index = focusable.indexOf(document.activeElement as HTMLElement);
  event.preventDefault();
  const nextIndex = index < 0
    ? event.shiftKey ? focusable.length - 1 : 0
    : (index + (event.shiftKey ? -1 : 1) + focusable.length) % focusable.length;
  focusable[nextIndex].focus();
}

/** Keep keyboard focus inside a modal even when the browser would land on body. */
export function cycleDialogFocus(event: ReactKeyboardEvent<HTMLDialogElement>): void {
  if (event.key === 'Tab') moveFocus(event.currentTarget, event);
}

/** If focus was moved outside by the browser or DOM updates, recover on the next Tab. */
export function bindDialogFocusRecovery(dialog: HTMLDialogElement | null): () => void {
  const recover = (event: KeyboardEvent) => {
    if (dialog?.open && dialog.matches(':modal') && event.key === 'Tab' && !dialog.contains(document.activeElement)) {
      moveFocus(dialog, event);
      event.stopPropagation();
    }
  };
  document.addEventListener('keydown', recover, true);
  return () => document.removeEventListener('keydown', recover, true);
}
