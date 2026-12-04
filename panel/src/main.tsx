import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import {
  MantineProvider,
  createTheme,
  type MantineColorsTuple,
} from "@mantine/core";
import { Notifications } from "@mantine/notifications";
import { QueryClientProvider } from "@tanstack/react-query";
import { BrowserRouter } from "react-router";
import "./styles/fonts.css";
import "@mantine/core/styles.css";
import "@mantine/notifications/styles.css";
import { queryClient } from "./api/client";
import { App } from "./App";
import { ErrorBoundary } from "./components/common";

// Logo blue (#294b97) as shade 6; the web tokens are in web/src/styles/tokens.css (docs/technical/web-frontend.md).
const ams: MantineColorsTuple = [
  "#eef2fb",
  "#dbe3f4",
  "#b8c7e8",
  "#92a9db",
  "#718ecf",
  "#4f72c0",
  "#294b97",
  "#223f80",
  "#1b3369",
  "#142752",
];
const MONTSERRAT =
  "'Montserrat Variable', system-ui, -apple-system, 'Segoe UI', Roboto, Arial, sans-serif";
const theme = createTheme({
  primaryColor: "ams",
  primaryShade: { light: 6, dark: 4 },
  colors: { ams },
  // Montserrat everywhere, as on the public web (D-061); self-hosted, see styles/fonts.css.
  fontFamily: MONTSERRAT,
  headings: { fontFamily: MONTSERRAT },
});

const root = document.getElementById("root");
if (!root) throw new Error("Missing #root");

createRoot(root).render(
  <StrictMode>
    <MantineProvider theme={theme} defaultColorScheme="auto">
      <Notifications position="top-right" />
      <ErrorBoundary>
        <QueryClientProvider client={queryClient}>
          <BrowserRouter basename="/admin">
            <App />
          </BrowserRouter>
        </QueryClientProvider>
      </ErrorBoundary>
    </MantineProvider>
  </StrictMode>,
);
