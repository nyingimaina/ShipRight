import Head from 'next/head';
import { useRouter } from 'next/router';
import AppShell from '@/modules/AppShell/AppShell';
import HomeChecklist from '@/modules/Home/HomeChecklist';

export default function Home() {
  const router = useRouter();
  // Only the actual home route renders. A mis-served deep link must never be silently shown as
  // something else — that made a broken static fallback look like a navigation bug.
  if (router.pathname !== '/') return null;
  return (
    <>
      <Head><title>ShipRight — Home</title></Head>
      <AppShell><HomeChecklist /></AppShell>
    </>
  );
}
