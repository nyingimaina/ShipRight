/** react-select painted with theme tokens, so it follows light and dark. */
export const selectStyles = {
  control: (b: object) => ({ ...b, background: 'var(--bg-input)', border: '1px solid var(--border-medium)', borderRadius: 10, minHeight: 44, minWidth: 'min(280px, 100%)' }),
  menu: (b: object) => ({ ...b, background: 'var(--bg-elevated)', zIndex: 20 }),
  option: (b: object, s: { isFocused: boolean }) => ({ ...b, background: s.isFocused ? 'var(--accent-dim)' : 'transparent', color: 'var(--text-primary)' }),
  singleValue: (b: object) => ({ ...b, color: 'var(--text-primary)' }),
  placeholder: (b: object) => ({ ...b, color: 'var(--text-muted)' }),
  input: (b: object) => ({ ...b, color: 'var(--text-primary)' }),
};
