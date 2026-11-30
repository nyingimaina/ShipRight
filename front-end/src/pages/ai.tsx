import Head from 'next/head';
import AppShell from '@/modules/AppShell/AppShell';
import AiSettings from '@/modules/AiSettings/AiSettings';

export default function AiPage() {
  return (
    <>
      <Head><title>ShipRight - AI</title></Head>
      <AppShell>
        <AiSettings />
      </AppShell>
    </>
  );
}
