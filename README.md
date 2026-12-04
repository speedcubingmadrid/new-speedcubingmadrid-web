# new-speedcubingmadrid-web
Repositorio para la nueva web de la asociacion.

- Documentación del proyecto: [`docs/`](docs/README.md)
- El material de trabajo (especificaciones iniciales, guía de desarrollo con decisiones `D-xxx`, registro de cambios y `CLAUDE.md`) es local y no se publica en el repositorio.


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
