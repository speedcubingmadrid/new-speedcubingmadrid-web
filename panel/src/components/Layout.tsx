import { useState, type ReactNode } from 'react';
import { Link as RouterLink, useLocation, useNavigate } from 'react-router';
import { AppShell, Burger, Button, Group, Image, NavLink, Text, Title } from '@mantine/core';
import { notifications } from '@mantine/notifications';
import { useDisclosure } from '@mantine/hooks';
import { logout } from '../api/client';
import type { Me } from '../api/types';
import logo1x from '../brand/logo-104.png';
import logo2x from '../brand/logo-208.png';

export type MenuLink = { to: string; label: string; end: boolean };
export type MenuItem = MenuLink | { label: string; children: MenuLink[] };

const BOARD_MENU: MenuItem[] = [
  { to: '/', label: 'Inicio', end: true },
  { to: '/personas', label: 'Personas', end: false },
  { to: '/socios', label: 'Socios', end: false },
  { to: '/documentos-socios', label: 'Documentos de socios', end: false },
  { to: '/exportar', label: 'Exportar', end: false },
  { to: '/informe-iva', label: 'Informe de IVA', end: false },
  {
    label: 'Liga',
    children: [
      { to: '/liga', label: 'Gestionar', end: false },
      { to: '/liga/familiares', label: 'Familiares', end: false },
      { to: '/liga/sin-wca', label: 'Socios sin WCA', end: false },
    ],
  },
  { to: '/galerias', label: 'Galerías', end: false },
  { to: '/privacidad', label: 'Privacidad', end: false },
  { to: '/registros-legales', label: 'Registros legales', end: false },
  { to: '/sistema', label: 'Sistema', end: false },
];

/** Menu per role: `board` sees everything built; `content_editor` only the content (galleries), never member data. */
export function menuFor(roles: readonly string[]): MenuItem[] {
  if (roles.includes('board')) return BOARD_MENU;
  return BOARD_MENU.filter((item) => 'to' in item && (item.to === '/' || item.to === '/galerias'));
}

/** Whether `link` is the current page: the longest matching link of the menu wins, so /liga/familiares is not also "Gestionar". */
export function isActive(link: MenuLink, pathname: string, menu: readonly MenuItem[]): boolean {
  const matches = (l: MenuLink) => (l.end ? pathname === l.to : pathname === l.to || pathname.startsWith(`${l.to}/`));
  const links = menu.flatMap((item) => ('children' in item ? item.children : [item]));
  const best = links.filter(matches).sort((a, b) => b.to.length - a.to.length)[0];
  return best === link;
}

/** A menu group: a real button (keyboard, `aria-expanded`) that shows or hides its links; open when one of them is current. */
function MenuGroup({ label, startOpened, children }: { label: string; startOpened: boolean; children: ReactNode }) {
  const [opened, setOpened] = useState(startOpened);
  return (
    <NavLink
      component="button"
      type="button"
      label={label}
      opened={opened}
      onChange={setOpened}
      aria-expanded={opened}
      childrenOffset="md"
    >
      {children}
    </NavLink>
  );
}

export function Layout({ me, children }: { me: Me; children: ReactNode }) {
  const [opened, { toggle, close }] = useDisclosure();
  const menu = menuFor(me.roles);
  const navigate = useNavigate();
  const { pathname } = useLocation();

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
          {menu.map((item) =>
            'children' in item ? (
              <MenuGroup key={item.label} label={item.label} startOpened={item.children.some((link) => isActive(link, pathname, menu))}>
                {item.children.map((link) => (
                  <NavLink
                    key={link.to}
                    component={RouterLink}
                    to={link.to}
                    label={link.label}
                    active={isActive(link, pathname, menu)}
                    aria-current={isActive(link, pathname, menu) ? 'page' : undefined}
                    onClick={close}
                  />
                ))}
              </MenuGroup>
            ) : (
              <NavLink
                key={item.to}
                component={RouterLink}
                to={item.to}
                label={item.label}
                active={isActive(item, pathname, menu)}
                aria-current={isActive(item, pathname, menu) ? 'page' : undefined}
                onClick={close}
              />
            ),
          )}
        </nav>
      </AppShell.Navbar>
      <AppShell.Main>{children}</AppShell.Main>
    </AppShell>
  );
}
