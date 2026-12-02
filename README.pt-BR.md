[English](README.en-US.md) · **Português**

# FIAP Games — Catalog API

O catálogo de jogos — apenas dado de referência de produto. Dono do schema `catalog` no Postgres. Não publica eventos do fluxo de compra e não consome nenhum; fica completamente fora desse fluxo (`../documentation/spec/notes.md` 1). Ele consome o `TokenRevokedEvent` — um evento transversal de infraestrutura de autenticação, sem relação com compras (`../documentation/spec/notes.md` 84).

## Rodar de forma independente

```bash
cp .env.example .env
docker compose up --build
```

Sobe este serviço mais seu próprio Postgres, MongoDB (avaliações) e Redis (cache). API em `localhost:8083`, Swagger em `/swagger`.

## Rodar como parte do sistema

Implantado pelo chart Helm [`orchestration`](https://github.com/tc2-fiap/orchestration) junto com os outros serviços de backend e o frontend — ver [`../orchestration/README.pt-BR.md`](../orchestration/README.pt-BR.md). Acessado pelo API Gateway Kong (a entrada única) em `/api/catalog/*` e `/api/quotations/*`.

## O que tem aqui

- `Domain/Game.cs` — Id, Title, Genre, Platform, Description, Price, ReleaseDate, CoverImageUrl (anulável, só para exibição — ver `../documentation/spec/notes.md` 41).
- CRUD completo com paginação e FluentValidation, protegido por JWT como todo outro serviço (um token emitido pelo [`users-api`](https://github.com/tc2-fiap/users-api) é aceito aqui sem nenhuma configuração compartilhada além do segredo de assinatura idêntico).
- Se auto-semeia com 8 jogos reais (capas reais, preços realistas em BRL) na inicialização, se o catálogo estiver vazio — idempotente, nunca re-semeia nem desfaz edições de admin.
- O [`orders-api`](https://github.com/tc2-fiap/orders-api) lê o preço de um jogo de forma síncrona daqui (`GET /api/catalog/{id}`) quando uma compra é feita — a única chamada síncrona em um sistema por outro lado orientado a eventos (`instructions.md` §6).
- `GET /api/quotations/usd-brl` — uma cotação USD→BRL ao vivo (Frankfurter, com fallback para ExchangeRate-API), cacheada no Redis por uma hora. Usada só para exibição: o frontend converte o preço em BRL de um jogo para USD quando o idioma da interface está em inglês, e nenhum campo de preço no backend muda de significado (`../documentation/spec/notes.md` 39).

- **Avaliações no MongoDB** (persistência poliglota, `../documentation/spec/notes.md` 100) — `GET /api/catalog/{id}/reviews`, `GET .../reviews/summary` (contagem + média), `PUT .../reviews/mine` (cria ou sobrescreve a avaliação do próprio usuário, nota 1–5, comentário opcional) e `DELETE .../reviews/mine`. Uma avaliação por usuário por jogo, garantida por um índice único no Mongo. O jogo continua no Postgres; a avaliação só referencia o id dele.
- **Avaliações como funcionalidade** (`../documentation/spec/notes.md` 108): `PUT`/`DELETE .../reviews/mine`, `GET .../reviews/mine` e, só para admin, `DELETE .../reviews/{reviewId}` (um critério e um motivo obrigatório) e `POST .../reviews/{reviewId}/restore`. Cada jogo traz **`ratingAverage`/`ratingCount` derivados**, recalculados de forma assíncrona pelo `GameReviewsChangedEvent` (publicado e consumido aqui), então `GET /api/catalog` aceita `minRating` e `sortBy=rating`. A avaliação guarda a etiqueta *comprou* (perguntada ao orders-api) e os nomes dos autores vêm do users-api; os dois falham abertos.
- **Cache Redis** (`IDistributedCache`) sobre a listagem do catálogo, jogos individuais, a cotação USD/BRL e os resumos de avaliações, invalidado a cada escrita. Uma queda do Redis degrada para cache miss — nunca derruba uma requisição. Sem `Redis:Host` configurado, o serviço usa um cache em processo.

## Testar

```bash
cd tests/FiapGames.Catalog.Tests && dotnet test
```

Os testes de integração sobem Postgres (e, no catálogo, MongoDB; nas notificações, DynamoDB Local) de verdade por Testcontainers, então precisam de **Docker** com acesso ao socket; sem ele são pulados com uma mensagem. A forma que roda em qualquer máquina, e mede a cobertura, é `scripts/test-all.sh` no repositório `orchestration` (ver [`TEST_COVERAGE.md`](https://github.com/tc2-fiap/documentation/blob/main/test-coverage/TEST_COVERAGE.md)).

## Documentação

A arquitetura completa, os contratos de eventos e o registro de decisões do projeto vivem no repositório `documentation` — [`github.com/tc2-fiap/documentation`](https://github.com/tc2-fiap/documentation) (ou `../documentation/` se você o tiver clonado como irmão) — ver [`ARCHITECTURE.pt-BR.md`](https://github.com/tc2-fiap/documentation/blob/main/architecture/ARCHITECTURE.pt-BR.md) e [`instructions.md`](https://github.com/tc2-fiap/documentation/blob/main/spec/instructions.md) §4.2 (em inglês).
