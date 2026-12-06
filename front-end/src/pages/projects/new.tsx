import Head from 'next/head';
import AppShell from '@/modules/AppShell/AppShell';
import DirectDeployWizard from '@/modules/DirectDeploy/DirectDeployWizard';

/** The one way a new project is created: a full-page wizard, with room for the repository, the server and the review. */
export default function NewProjectPage() {
  return (
    <>
      <Head><title>ShipRight — New project</title></Head>
      <AppShell>
        <DirectDeployWizard />
      </AppShell>
    </>
  );
}
