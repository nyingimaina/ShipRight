import { useRouter } from "next/router";
import SidekickMenu from "jattac.libs.web.zest-sidekick-menu";
import { RiLogoutCircleLine } from "react-icons/ri";
import ThemeToggle from "@/shared/theme/ThemeToggle";
import { useTheme } from "@/shared/theme/ThemeContext";
import { authApi, useAuthStore } from "@/shared/auth";
import styles from "./Styles/AppShell.module.css";
import { useServerVersion, useServerMode } from "@/shared/serverInfo";
import { useInRootShell } from "@/shared/layout/ShellContext";
import CompanySwitcher from "./CompanySwitcher";
import InstallBanner from "@/shared/pwa/InstallBanner";
import UpdateBanner from "@/modules/Updates/UpdateBanner";
import { visibleMenu } from "./menu";
import CommandPalette from "./CommandPalette";

interface Props {
  children: React.ReactNode;
}

export default function AppShell({ children }: Props) {
  const router = useRouter();
  const clearAuth = useAuthStore((s) => s.clearAuth);
  const role = useAuthStore((s) => s.user?.role);
  const isAdmin = role === 'Admin';
  const version = useServerVersion();
  const { theme } = useTheme();
  const inRootShell = useInRootShell();
  const mode = useServerMode();

  // Pages still wrap themselves in AppShell; under the root layout that would draw a second sidebar.
  if (inRootShell) return <>{children}</>;

  const handleLogout = async () => {
    // Desktop mode has no sign-in endpoints; the call fails harmlessly and we clear anyway.
    try {
      await authApi.logout();
    } catch {
      // The cookie may already be gone; sign the person out locally regardless.
    }
    clearAuth();
    router.push("/login");
  };

  // The menu is a hierarchy, not a list: the two things a person works with first, then the tools grouped by what
  // they do. Groups collapse, so the pane never becomes a wall of unrelated destinations.
  const go = (path: string) => () => router.push(path);

  const visibleItems = visibleMenu({ mode, isAdmin, go });

  return (
    <>
      <SidekickMenu
        items={visibleItems}
        navigationStyle="accordion"
        searchEnabled={false}
        favouritesEnabled={false}
        side="left"
        swipeEnabled
        railCollapsible
        onboardingHint="auto"
        menuLabel="Open ShipRight menu"
        zest={{
          theme,
          visualOptions: { size: "md", radius: "lg", surface: "translucent" },
          motionOptions: { intensity: "playful", reducedMotion: "auto" },
        }}
        headerContent={
          <div className={styles.header}>
            <div className={styles.headerTitle}>ShipRight{version && <span className={styles.headerVersion}>v{version}</span>}</div>
            <div className={styles.headerSub}>Build. Ship. Done.</div>
            <CompanySwitcher />
          </div>
        }
        footerContent={
          <div className={styles.footer}>
            <ThemeToggle />
            <button
              className={styles.logoutBtn}
              onClick={handleLogout}
              title="Sign out"
            >
              <RiLogoutCircleLine size={16} />
            </button>
          </div>
        }
      />
      <CommandPalette mode={mode} isAdmin={isAdmin} />
      <main className={styles.content}>
        <div className={styles.page}>{children}</div>
      </main>
      <InstallBanner />
      <UpdateBanner enabled={mode === 'desktop'} />
    </>
  );
}