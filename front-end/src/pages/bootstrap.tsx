import Head from 'next/head';
import AppShell from '@/modules/AppShell/AppShell';
import BootstrapDeployment from '@/modules/BootstrapDeployment/BootstrapDeployment';

export default function BootstrapPage() {
  return (
    <>
      <Head><title>ShipRight - Bootstrap a deployment</title></Head>
      <AppShell>
        <BootstrapDeployment />
      </AppShell>
    </>
  );
}
