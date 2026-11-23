# new-speedcubingmadrid-web
Repositorio para la nueva web de la asociacion.

- Documentación del proyecto: [`docs/`](docs/README.md)
- Guía de desarrollo (plan técnico paso a paso, en inglés): [`initial-docs/dev-guide/`](initial-docs/dev-guide/README.md)
- Documentos iniciales (análisis, especificaciones y plan de tareas, en español): [`initial-docs/`](initial-docs/)
- Normas de trabajo para Claude Code: [`CLAUDE.md`](CLAUDE.md)


---

## English

Source code of the new website of **Asociación Madrileña de Speedcubing (AMS)**, replacing the WordPress site: public web, member area, membership payments (Stripe), WCA integration and an admin panel.

### Stack

.NET 10 modular monolith (API) + PostgreSQL 17 + Astro (public web) + React (admin panel), served behind Caddy with Docker Compose. Infrastructure as code with Terraform (AWS Lightsail), CI with GitHub Actions.

### Quick start

Prerequisites: Docker with Compose v2.

```bash
cp .env.example .env   # fill in the placeholders you need
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.dev.yml up --build
```

Then open https://localhost (Caddy internal CA, see the local development guide) and http://localhost:8025 for Mailpit.

### Documentation

- [Project docs](docs/README.md)
- [Local development](docs/technical/local-development.md)
- [Infrastructure](docs/technical/infrastructure.md)
- [Security policy](SECURITY.md)

### License

Code: [Apache-2.0](LICENSE) (see [NOTICE](NOTICE)). AMS texts, logo and images are **not** covered by the Apache-2.0 license.
