import { ReactNode } from "react";
import styles from "../styles.css";

/** Modals and menus render outside the page, so each surface brings the stylesheet with it. */
export default function Styled({ className, children }: { className: string; children: ReactNode }) {
  return (
    <div className={className}>
      <style>{styles}</style>
      {children}
    </div>
  );
}
