interface IconProps {
  className?: string;
}

export function WindowsIcon({ className = 'w-4 h-4' }: IconProps) {
  return (
    <svg className={className} viewBox="0 0 16 16" fill="currentColor" aria-hidden="true">
      <path d="M1 2.55 7.2 1.7v6H1V2.55Zm7.2-1L15 .6v7.1H8.2V1.55ZM1 8.7h6.2v6l-6.2-.85V8.7Zm7.2 0H15v7.1l-6.8-.95V8.7Z" />
    </svg>
  );
}

export function WindowsColorStartIcon({ className = 'w-4 h-4' }: IconProps) {
  return (
    <svg className={className} viewBox="0 0 24 24" aria-hidden="true">
      <rect x="2" y="2" width="9.2" height="9.2" rx="1.2" fill="#4CC2FF" />
      <rect x="12.8" y="2" width="9.2" height="9.2" rx="1.2" fill="#2BA7F6" />
      <rect x="2" y="12.8" width="9.2" height="9.2" rx="1.2" fill="#1888E8" />
      <rect x="12.8" y="12.8" width="9.2" height="9.2" rx="1.2" fill="#0067C0" />
    </svg>
  );
}

export function GitHubIcon({ className = 'w-4 h-4' }: IconProps) {
  return (
    <svg className={className} viewBox="0 0 24 24" fill="currentColor" aria-hidden="true">
      <path d="M12 .5C5.65.5.5 5.65.5 12c0 5.08 3.29 9.39 7.86 10.91.57.1.78-.25.78-.55v-1.94c-3.2.7-3.87-1.36-3.87-1.36-.52-1.33-1.28-1.69-1.28-1.69-1.05-.72.08-.7.08-.7 1.16.08 1.77 1.19 1.77 1.19 1.03 1.77 2.7 1.26 3.36.96.1-.75.4-1.26.73-1.55-2.55-.29-5.24-1.28-5.24-5.68 0-1.25.45-2.28 1.18-3.08-.12-.29-.51-1.46.11-3.04 0 0 .97-.31 3.16 1.18a10.94 10.94 0 0 1 5.76 0c2.2-1.49 3.16-1.18 3.16-1.18.63 1.58.23 2.75.11 3.04.74.8 1.18 1.83 1.18 3.08 0 4.41-2.7 5.39-5.27 5.67.42.36.79 1.07.79 2.16v3.2c0 .31.21.66.79.55A11.51 11.51 0 0 0 23.5 12C23.5 5.65 18.35.5 12 .5Z" />
    </svg>
  );
}

export function BilibiliIcon({ className = 'w-4 h-4' }: IconProps) {
  return (
    <svg className={className} viewBox="0 0 24 24" fill="currentColor" aria-hidden="true">
      <path d="M17.81 4.65h1.89c1.27 0 2.3 1.03 2.3 2.3v10.1c0 1.27-1.03 2.3-2.3 2.3H4.3c-1.27 0-2.3-1.03-2.3-2.3V6.95c0-1.27 1.03-2.3 2.3-2.3h1.89L4.7 3.16a.75.75 0 1 1 1.06-1.06l2.55 2.55h7.38l2.55-2.55a.75.75 0 0 1 1.06 1.06l-1.49 1.49ZM4.3 6.15a.8.8 0 0 0-.8.8v10.1c0 .44.36.8.8.8h15.4c.44 0 .8-.36.8-.8V6.95a.8.8 0 0 0-.8-.8H4.3Zm4.2 3.35c.55 0 1 .45 1 1v2.2a1 1 0 1 1-2 0v-2.2c0-.55.45-1 1-1Zm7 0c.55 0 1 .45 1 1v2.2a1 1 0 1 1-2 0v-2.2c0-.55.45-1 1-1Z" />
    </svg>
  );
}

export function PrevTrackIcon({ className = 'w-4 h-4' }: IconProps) {
  return (
    <svg className={className} viewBox="0 0 16 16" fill="currentColor" aria-hidden="true">
      <rect x="2.2" y="3" width="1.6" height="10" rx="0.8" />
      <path d="M13.2 3.6c0-.66-.72-1.06-1.28-.72L5.35 7.28a.84.84 0 0 0 0 1.44l6.57 4.4c.56.34 1.28-.06 1.28-.72V3.6Z" />
    </svg>
  );
}

export function NextTrackIcon({ className = 'w-4 h-4' }: IconProps) {
  return (
    <svg className={className} viewBox="0 0 16 16" fill="currentColor" aria-hidden="true">
      <rect x="12.2" y="3" width="1.6" height="10" rx="0.8" />
      <path d="M2.8 3.6c0-.66.72-1.06 1.28-.72l6.57 4.4a.84.84 0 0 1 0 1.44l-6.57 4.4c-.56.34-1.28-.06-1.28-.72V3.6Z" />
    </svg>
  );
}

export function PlayGlyph({ className = 'w-4 h-4' }: IconProps) {
  return (
    <svg className={className} viewBox="0 0 16 16" fill="currentColor" aria-hidden="true">
      <path d="M4.2 3.05c0-.68.74-1.1 1.32-.74l7.52 4.95a.87.87 0 0 1 0 1.48l-7.52 4.95c-.58.36-1.32-.06-1.32-.74V3.05Z" />
    </svg>
  );
}

export function PauseGlyph({ className = 'w-4 h-4' }: IconProps) {
  return (
    <svg className={className} viewBox="0 0 16 16" fill="currentColor" aria-hidden="true">
      <rect x="3.5" y="2.8" width="3.1" height="10.4" rx="1.1" />
      <rect x="9.4" y="2.8" width="3.1" height="10.4" rx="1.1" />
    </svg>
  );
}

export function LyricBadgeIcon({ className = 'w-4 h-4' }: IconProps) {
  return (
    <svg className={className} viewBox="0 0 20 20" fill="none" stroke="currentColor" strokeWidth="1.5" aria-hidden="true">
      <rect x="2.5" y="3.5" width="15" height="11.5" rx="2.5" />
      <path d="M6 7.5h8M6 11h5" strokeLinecap="round" />
      <circle cx="10" cy="17.5" r="1" fill="currentColor" stroke="none" />
    </svg>
  );
}
