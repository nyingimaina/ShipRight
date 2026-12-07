import Head from 'next/head';
import { useState } from 'react';
import AppShell from '@/modules/AppShell/AppShell';
import DirectDeployWizard from '@/modules/DirectDeploy/DirectDeployWizard';
import DatabaseProjectWizard from '@/modules/DirectDeploy/DatabaseProjectWizard';
import StartChoice, { ProjectOutcome } from '@/modules/DirectDeploy/StartChoice';

/** The one way a new project is created: choose the outcome, then answer only that outcome's questions. */
export default function NewProjectPage() {
  const [outcome, setOutcome] = useState<ProjectOutcome | null>(null);

  return (
    <>
      <Head><title>ShipRight — New project</title></Head>
      <AppShell>
        {outcome === 'app' ? <DirectDeployWizard />
          : outcome === 'database' ? <DatabaseProjectWizard />
            : <StartChoice onPick={setOutcome} />}
      </AppShell>
    </>
  );
}
