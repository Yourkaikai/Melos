import type { CSSProperties } from 'react';

export interface SegmentedOption<T extends string | number> {
  value: T;
  label: string;
}

interface SegmentedControlProps<T extends string | number> {
  options: readonly SegmentedOption<T>[];
  value: T;
  onChange: (value: T) => void;
  ariaLabel: string;
  className?: string;
}

export function SegmentedControl<T extends string | number>({
  options,
  value,
  onChange,
  ariaLabel,
  className = '',
}: SegmentedControlProps<T>) {
  const activeIndex = options.findIndex((option) => option.value === value);
  const groupStyle = { '--segments': options.length, '--selection': activeIndex } as CSSProperties;

  return (
    <div
      style={groupStyle}
      role="group"
      aria-label={ariaLabel}
      className={'seg-control' + (className ? ' ' + className : '')}
    >
      {activeIndex >= 0 && <span className="seg-control__pill" aria-hidden="true" />}
      {options.map((opt) => {
        const active = opt.value === value;
        return (
          <button
            key={String(opt.value)}
            type="button"
            className="seg-control__btn"
            aria-pressed={active}
            onClick={() => onChange(opt.value)}
          >
            {opt.label}
          </button>
        );
      })}
    </div>
  );
}
