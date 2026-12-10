import { render, screen } from '@testing-library/react';
import AppCard from '../AppCard';
import AppField from '../AppField';
import AppPageHeader from '../AppPageHeader';

it('titles a page with one heading and says what it is for', () => {
  render(<AppPageHeader title="Databases">Back up your data.</AppPageHeader>);
  expect(screen.getByRole('heading', { level: 1, name: 'Databases' })).toBeInTheDocument();
  expect(screen.getByText('Back up your data.')).toBeInTheDocument();
});

it('names a card section', () => {
  render(<AppCard title="Settings">body</AppCard>);
  expect(screen.getByRole('region', { name: 'Settings' })).toHaveTextContent('body');
});

it('ties a label and its hint to the input', () => {
  render(<AppField label="User name" hint="Usually root">{props => <input {...props} />}</AppField>);
  expect(screen.getByLabelText('User name')).toHaveAccessibleDescription('Usually root');
});
