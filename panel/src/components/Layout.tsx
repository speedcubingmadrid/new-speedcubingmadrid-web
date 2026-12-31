import type { ReactNode } from 'react';
import { NavLink as RouterLink, useNavigate } from 'react-router';
import { AppShell, Burger, Button, Group, Image, NavLink, Text, Title } from '@mantine/core';
import { notifications } from '@mantine/notifications';
import { useDisclosure } from '@mantine/hooks';
import { logout } from '../api/client';
import type { Me } from '../api/types';
import logo1x from '../brand/logo-104.png';
import logo2x from '../brand/logo-208.png';

const BOARD_MENU = [
  { to: '/', label: 'Inicio', end: true },
  { to: '/personas', label: 'Personas', end: false },
  { to: '/socios', label: 'Socios', end: false },
  { to: '/documentos-socios', label: 'Documentos de socios', end: false },
  { to: '/exportar', label: 'Exportar', end: false },
  { to: '/informe-iva', label: 'Informe de IVA', end: false },
  { to: '/liga', label: 'Liga AMS', end: false },
  { to: '/privacidad', label: 'Privacidad', end: false },
  { to: '/registros-legales', label: 'Registros legales', end: false },
  { to: '/sistema', label: 'Sistema', end: false },
];

/** Menu per role: `board` sees everything built; `content_editor` has nothing in the MVP (no member data ever). */
export function menuFor(roles: readonly string[]): { to: string; label: string; end: boolean }[] {
  if (roles.includes('board')) return BOARD_MENU;
  return BOARD_MENU.slice(0, 1);
}

export function Layout({ me, children }: { me: Me; children: ReactNode }) {
  const [opened, { toggle, close }] = useDisclosure();
  const menu = menuFor(me.roles);
  const navigate = useNavigate();

  // After signing out the gate is rendered by App (the `me` query is null); also reset the URL to the panel root.
  const signOut = () => {
    logout().then(
      () => void navigate('/', { replace: true }),
      () =>
        notifications.show({
          color: 'red',
          message: 'No se ha podido cerrar la sesión. Inténtalo de nuevo.',
        }),
    );
  };

  return (
    <AppShell
      header={{ height: 56 }}
      navbar={{ width: 220, breakpoint: 'sm', collapsed: { mobile: !opened } }}
      padding="md"
    >
      <AppShell.Header>
        <Group h="100%" px="md" justify="space-between" wrap="nowrap">
          <Group wrap="nowrap">
            <Burger opened={opened} onClick={toggle} hiddenFrom="sm" size="sm" aria-label="Menú" />
            <Image src={logo1x} srcSet={`${logo1x} 1x, ${logo2x} 2x`} w={34} h={36} alt="" />
            <Title order={4}>Panel AMS</Title>
          </Group>
          <Group wrap="nowrap" gap="sm">
            <Text size="sm" visibleFrom="xs">
              {me.name || me.email}
            </Text>
            <Button size="compact-sm" variant="default" onClick={signOut}>
              Salir
            </Button>
          </Group>
        </Group>
      </AppShell.Header>
      <AppShell.Navbar p="sm">
        <nav aria-label="Principal">
          {menu.map((item) => (
            <NavLink
              key={item.to}
              component={RouterLink}
              to={item.to}
              end={item.end}
              label={item.label}
              onClick={close}
            />
          ))}
        </nav>
      </AppShell.Navbar>
      <AppShell.Main>{children}</AppShell.Main>
    </AppShell>
  );
}
