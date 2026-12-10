import { healthSentence } from '../ProjectHealth';

const ago = (hours: number) => new Date(Date.now() - hours * 3600_000).toISOString();

it('says when it was released and backed up', () => {
  expect(healthSentence({ lastDeployedAt: ago(48), lastBuild: { status: 'Deployed' } }, { lastBackupAt: ago(3) }))
    .toBe('Released 2 days ago · backed up 3 hours ago');
});

it('puts a failure first', () => {
  expect(healthSentence({ lastDeployedAt: ago(48), lastBuild: { status: 'DeployFailed' } }, undefined))
    .toBe('Last release failed');
});

it('warns about a database that has never been backed up', () => {
  expect(healthSentence({ lastDeployedAt: null, lastBuild: null }, { lastBackupAt: null }))
    .toBe('Not released yet · never backed up');
});

it('says nothing when it does not know', () => {
  expect(healthSentence(null, undefined)).toBe('');
});
