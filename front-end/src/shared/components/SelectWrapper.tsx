import Select from 'react-select';
import type { StylesConfig } from 'react-select';

/** One choice in a [SelectWrapper]. */
export interface SelectOption {
  value: string;
  label: string;
}

interface Props {
  options: SelectOption[];
  value: string;
  onChange: (value: string) => void;
  placeholder?: string;
  isDisabled?: boolean;
  inputId?: string;
  ariaLabel?: string;
}

// react-select needs real values in its style objects; the app tokens are valid CSS values, so the control follows
// the same palette, focus ring and radius as every other input instead of carrying its own theme.
const styles: StylesConfig<SelectOption, false> = {
  container: (base) => ({ ...base, width: '100%' }),
  control: (base, state) => ({
    ...base,
    backgroundColor: 'var(--bg-input, var(--bg-card))',
    borderColor: state.isFocused ? 'var(--accent)' : 'var(--border-subtle)',
    borderRadius: 10,
    minHeight: 42,
    boxShadow: state.isFocused ? '0 0 0 3px color-mix(in srgb, var(--accent) 22%, transparent)' : 'none',
    '&:hover': { borderColor: 'var(--accent)' },
  }),
  menu: (base) => ({
    ...base,
    backgroundColor: 'var(--bg-card)',
    border: '1px solid var(--border-subtle)',
    borderRadius: 10,
    overflow: 'hidden',
    zIndex: 40,
  }),
  menuPortal: (base) => ({ ...base, zIndex: 9999 }),
  option: (base, state) => ({
    ...base,
    backgroundColor: state.isFocused ? 'color-mix(in srgb, var(--accent) 14%, transparent)' : 'transparent',
    color: 'var(--text-primary)',
    cursor: 'pointer',
  }),
  singleValue: (base) => ({ ...base, color: 'var(--text-primary)' }),
  input: (base) => ({ ...base, color: 'var(--text-primary)' }),
  placeholder: (base) => ({ ...base, color: 'var(--text-muted)' }),
  indicatorSeparator: () => ({ display: 'none' }),
  dropdownIndicator: (base) => ({ ...base, color: 'var(--text-muted)' }),
};

/** A single-choice dropdown in the app's own skin. Used where a native select would hide a long, searchable list. */
export default function SelectWrapper({ options, value, onChange, placeholder, isDisabled, inputId, ariaLabel }: Props) {
  const selected = options.find((option) => option.value === value) ?? null;

  return (
    <Select<SelectOption, false>
      inputId={inputId}
      aria-label={ariaLabel}
      options={options}
      value={selected}
      onChange={(option) => onChange(option?.value ?? '')}
      placeholder={placeholder}
      isDisabled={isDisabled}
      isSearchable
      menuPortalTarget={typeof document === 'undefined' ? undefined : document.body}
      menuPosition="fixed"
      classNamePrefix="shipright-select"
      styles={styles}
    />
  );
}
