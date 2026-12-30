import { showContextMenu, showModal } from "@decky/ui";
import { ReactNode } from "react";

// Modals and menus live outside the page, so they are closed by hand when it goes away.
const open = new Set<() => void>();

export function openModal(content: ReactNode) {
  const handle = showModal(content);
  open.add(() => handle?.Close());
}

export function openMenu(menu: ReactNode, target?: EventTarget) {
  const handle = showContextMenu(menu, target);
  open.add(() => handle?.Hide());
}

export function closeOverlays() {
  open.forEach(close => {
    try {
      close();
    } catch {
      // Already closed by the user.
    }
  });
  open.clear();
}
