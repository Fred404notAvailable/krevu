export type BlueprintCategory = 'web' | 'app' | 'backend' | 'devops';
export type SkillLevel = 'beginner' | 'technical';

export interface BlueprintField {
  id: string;
  label: string;
  placeholder: string;
  defaultValue?: string;
  options?: ReadonlyArray<string>;
  technicalOnly?: boolean;
}

export interface StackSpec {
  techStack: string;
  systemRequirements: string;
  stackPresets?: ReadonlyArray<string>;
}

export interface ProjectBlueprint {
  id: string;
  category: BlueprintCategory;
  level: SkillLevel;
  title: string;
  summary: string;
  beginnerHint: string;
  defaultSpecs: StackSpec;
  fields: ReadonlyArray<BlueprintField>;
  buildPrompt(values: Record<string, string>, level: SkillLevel): string;
}

export function appendRequirementsAndStack(basePrompt: string, techStack?: string, systemRequirements?: string): string {
  const parts = [basePrompt.trim()];
  const stack = techStack?.trim();
  const sys = systemRequirements?.trim();
  if (stack) parts.push(`Tech stack: ${stack}.`);
  if (sys) parts.push(`System requirements: ${sys}.`);
  return parts.filter(Boolean).join('\n\n');
}

export const BLUEPRINT_CATEGORIES: ReadonlyArray<{ id: BlueprintCategory | 'all' | 'custom'; label: string }> = [
  { id: 'all', label: 'All' },
  { id: 'web', label: 'Web App' },
  { id: 'app', label: 'App / Full-Stack' },
  { id: 'backend', label: 'Backend / API' },
  { id: 'devops', label: 'DevOps & Tests' },
  { id: 'custom', label: 'Saved & Slash' },
];

const val = (values: Record<string, string>, key: string, fallback: string) =>
  (values[key] ?? '').trim() || fallback;

export const PROJECT_BLUEPRINTS: ReadonlyArray<ProjectBlueprint> = [
  {
    id: 'bp-website',
    category: 'web',
    level: 'beginner',
    title: 'Website / Landing Page',
    summary: 'Responsive website for a product, tourism guide, business, or portfolio.',
    beginnerHint: 'Best if you want a clean live website without choosing frameworks.',
    defaultSpecs: {
      techStack: 'HTML5, CSS3, Vanilla JavaScript (index.html)',
      systemRequirements: 'Modern browser support (390px mobile to 1280px desktop), zero external CDN dependencies, lightweight static serve',
      stackPresets: [
        'HTML5, CSS3, Vanilla JavaScript (index.html)',
        'React + Vite + TypeScript',
        'React + Tailwind CSS',
      ],
    },
    fields: [
      { id: 'topic', label: 'What is the website about?', placeholder: 'e.g. Tourism website for Kanniyakumari', defaultValue: 'Local specialty coffee & bakery landing page' },
      { id: 'sections', label: 'Main sections to include', placeholder: 'e.g. Hero, highlights, gallery, visitor guide', defaultValue: 'Hero banner, top highlights, interactive cards, visitor details' },
      { id: 'style', label: 'Visual theme', placeholder: 'Choose a style', defaultValue: 'Modern dark with light-mode toggle', options: ['Modern dark with light-mode toggle', 'Minimal light editorial', 'Vibrant coastal & warm'] },
      { id: 'stack', label: 'Preferred web stack', placeholder: 'Auto', defaultValue: 'Static HTML, CSS, and vanilla JavaScript (index.html)', options: ['Static HTML, CSS, and vanilla JavaScript (index.html)', 'React + Vite + TypeScript', 'React + Tailwind SPA'], technicalOnly: true },
    ],
    buildPrompt(values, level) {
      const topic = val(values, 'topic', 'Modern product showcase website');
      const sections = val(values, 'sections', 'Hero banner, highlights, and call-to-action');
      const style = val(values, 'style', 'Modern dark with light-mode toggle');
      const stack = level === 'technical'
        ? val(values, 'stack', 'Static HTML, CSS, and vanilla JavaScript (index.html)')
        : 'clean responsive HTML, CSS, and interactive JavaScript with an index.html entrypoint';
      return `Create a responsive website for: ${topic}. Include these sections: ${sections}. Use a ${style} visual style, built with ${stack}, mobile + desktop layouts, and clean interactive controls.`;
    },
  },
  {
    id: 'bp-web-app',
    category: 'app',
    level: 'beginner',
    title: 'Interactive App / Dashboard',
    summary: 'Browser-based app with state, filters, forms, and interactive views.',
    beginnerHint: 'Great for trackers, planners, booking flows, and admin dashboards.',
    defaultSpecs: {
      techStack: 'HTML/CSS/JS or React + Vite + TypeScript, localStorage persistence',
      systemRequirements: 'Node.js 20+, npm, responsive 390px–1280px UI, accessible controls, automated unit tests',
      stackPresets: [
        'HTML/CSS/JS or React + Vite + TypeScript, localStorage persistence',
        'React + TypeScript + Tailwind CSS',
        'React + Node/Express + SQLite',
      ],
    },
    fields: [
      { id: 'purpose', label: 'What should the app do?', placeholder: 'e.g. Expense and trip budget planner', defaultValue: 'Interactive task & budget planner dashboard' },
      { id: 'features', label: 'Core actions for users', placeholder: 'e.g. Add, filter, mark done, summary metrics', defaultValue: 'Create/edit items, search and category filters, live summary metrics' },
      { id: 'persistence', label: 'How should data be saved?', placeholder: 'Local browser storage', defaultValue: 'Local browser storage (no login needed)', options: ['Local browser storage (no login needed)', 'Backend API + persistent database with user login'] },
      { id: 'stack', label: 'App architecture', placeholder: 'Single-page web app', defaultValue: 'HTML/CSS/JS or React + Vite single-page app', options: ['HTML/CSS/JS or React + Vite single-page app', 'React + TypeScript + Node/Express REST API'], technicalOnly: true },
    ],
    buildPrompt(values, level) {
      const purpose = val(values, 'purpose', 'Interactive planner web application');
      const features = val(values, 'features', 'Create, edit, search, filter, and summary cards');
      const persistence = val(values, 'persistence', 'Local browser storage (no login needed)');
      const stack = level === 'technical'
        ? ` Architecture: ${val(values, 'stack', 'HTML/CSS/JS or React + Vite single-page app')}.`
        : '';
      return `Build an interactive web application for: ${purpose}. Core features: ${features}. Data persistence: ${persistence}.${stack} Ensure responsive layouts across mobile and desktop, clear empty states, and automated tests.`;
    },
  },
  {
    id: 'bp-fullstack',
    category: 'app',
    level: 'technical',
    title: 'Full-Stack App (UI + API + DB)',
    summary: 'End-to-end app pairing a frontend client, typed backend API, database, and tests.',
    beginnerHint: 'Includes user accounts, persistent database tables, and API endpoints.',
    defaultSpecs: {
      techStack: 'React + TypeScript frontend, Node.js/Express REST API, SQLite/PostgreSQL',
      systemRequirements: 'Node.js 20+, SQL database, Docker-ready container setup, 1 GiB+ RAM, integration tests passing',
      stackPresets: [
        'React + TypeScript frontend, Node.js/Express REST API, SQLite/PostgreSQL',
        'React + Python FastAPI + SQLite',
        'React + ASP.NET Core Minimal API + PostgreSQL',
      ],
    },
    fields: [
      { id: 'domain', label: 'Application domain', placeholder: 'e.g. Clinic appointment booking portal', defaultValue: 'Team project & issue tracker' },
      { id: 'entities', label: 'Main data models', placeholder: 'e.g. users, bookings, services', defaultValue: 'users, items, activity_logs' },
      { id: 'auth', label: 'Authentication', placeholder: 'JWT bearer auth', defaultValue: 'JWT sign-in with role checks', options: ['JWT sign-in with role checks', 'Session cookie auth', 'Public / API key'] },
      { id: 'stack', label: 'Tech stack', placeholder: 'React + Node API + SQLite/Postgres', defaultValue: 'Frontend UI + Node TypeScript API + SQL storage', options: ['Frontend UI + Node TypeScript API + SQL storage', 'React + Python FastAPI + SQLite', 'React + ASP.NET Core Minimal API'], technicalOnly: true },
    ],
    buildPrompt(values, level) {
      const domain = val(values, 'domain', 'Team workflow portal');
      const entities = val(values, 'entities', 'users, items');
      const auth = val(values, 'auth', 'JWT sign-in with role checks');
      const stack = level === 'technical'
        ? val(values, 'stack', 'Frontend UI + Node TypeScript API + SQL storage')
        : 'clean UI, REST backend, and database schema';
      return `Build a full-stack application for: ${domain} using ${stack}. Model entities (${entities}) with ${auth}, input validation, clear error handling, responsive UI connected to the API, and passing integration tests.`;
    },
  },
  {
    id: 'bp-backend-api',
    category: 'backend',
    level: 'technical',
    title: 'Backend REST API Service',
    summary: 'Production-style HTTP endpoints with schema validation, auth guards, and unit tests.',
    beginnerHint: 'Focuses strictly on server routes, database queries, and tests.',
    defaultSpecs: {
      techStack: 'Node.js 24 TypeScript HTTP server, Zod/manual schema validation, node:test',
      systemRequirements: 'Node.js 24+ (or configured runtime), stateless /health endpoint, strict auth/400/404 status codes, zero hardcoded secrets',
      stackPresets: [
        'Node.js 24 TypeScript HTTP server, Zod/manual schema validation, node:test',
        'Python 3.12 + FastAPI + Pydantic + pytest',
        'C# .NET 10 Minimal API + xUnit',
      ],
    },
    fields: [
      { id: 'resources', label: 'API resources / purpose', placeholder: 'e.g. Orders, products, and inventory API', defaultValue: 'Users, auth tokens, and records CRUD' },
      { id: 'runtime', label: 'Backend runtime', placeholder: 'Node TypeScript', defaultValue: 'Node TypeScript HTTP server', options: ['Node TypeScript HTTP server', 'Python FastAPI', 'C# .NET Minimal API', 'Go net/http'] },
      { id: 'security', label: 'Security & validation', placeholder: 'Bearer auth & 400/404 guards', defaultValue: 'Strict input validation, auth middleware, 404/403 status checks', technicalOnly: true },
    ],
    buildPrompt(values) {
      const resources = val(values, 'resources', 'Users and core resource endpoints');
      const runtime = val(values, 'runtime', 'Node TypeScript HTTP server');
      const security = val(values, 'security', 'Strict input validation, auth middleware, and proper HTTP error responses');
      return `Build a backend REST API in ${runtime} for ${resources}. Include ${security}, a /health endpoint, and comprehensive automated unit/integration tests covering happy and error paths.`;
    },
  },
  {
    id: 'bp-worker-webhook',
    category: 'backend',
    level: 'technical',
    title: 'Webhook / Background Worker',
    summary: 'Verified webhook ingestion, idempotency, retries, and structured logging.',
    beginnerHint: 'Best for integrations, notifications, and scheduled background jobs.',
    defaultSpecs: {
      techStack: 'Node.js TypeScript or Python worker, HMAC-SHA256 verification, SQLite/JSON store',
      systemRequirements: 'Idempotency key deduplication, bounded exponential backoff retries, structured logs, Docker-ready',
      stackPresets: [
        'Node.js TypeScript or Python worker, HMAC-SHA256 verification, SQLite/JSON store',
        'Python FastAPI webhook receiver + async worker',
      ],
    },
    fields: [
      { id: 'source', label: 'Event or webhook source', placeholder: 'e.g. Stripe / GitHub / order events', defaultValue: 'Order status and notification events' },
      { id: 'guarantees', label: 'Reliability rules', placeholder: 'Signature verify + idempotency + retries', defaultValue: 'HMAC signature verification, idempotent processing, and dead-letter error handling' },
    ],
    buildPrompt(values) {
      const source = val(values, 'source', 'Webhook event pipeline');
      const guarantees = val(values, 'guarantees', 'Signature verification, idempotency, and retry handling');
      return `Implement a reliable webhook and background processing service for ${source} with ${guarantees}, structured logs, and tests for duplicate, invalid, and failed deliveries.`;
    },
  },
  {
    id: 'bp-devops',
    category: 'devops',
    level: 'technical',
    title: 'Docker, CI & Security Setup',
    summary: 'Containerization, healthchecks, CI test/build stages, and vulnerability scanning.',
    beginnerHint: 'Packages an existing project so it builds and tests cleanly anywhere.',
    defaultSpecs: {
      techStack: 'Docker multi-stage build, Docker Compose, Jenkins / GitHub Actions, Trivy, Prometheus',
      systemRequirements: 'Docker Engine 24+, non-root container user, HTTP /health check, Trivy CRITICAL/HIGH scan, works on 1–2 GiB RAM hosts',
      stackPresets: [
        'Docker multi-stage build, Docker Compose, Jenkins / GitHub Actions, Trivy, Prometheus',
        'Kubernetes YAML + Kustomize + Prometheus ServiceMonitor',
      ],
    },
    fields: [
      { id: 'target', label: 'Target app / services', placeholder: 'e.g. Web + API + database', defaultValue: 'Web + API service' },
      { id: 'ci', label: 'CI & scan workflow', placeholder: 'Jenkins or GitHub Actions + Trivy', defaultValue: 'Automated build, tests, Trivy filesystem/image scan, and healthcheck', options: ['Automated build, tests, Trivy filesystem/image scan, and healthcheck', 'Jenkins pipeline + Docker Compose', 'GitHub Actions + Kubernetes manifests'] },
    ],
    buildPrompt(values) {
      const target = val(values, 'target', 'current project');
      const ci = val(values, 'ci', 'Automated build, tests, Trivy scan, and healthcheck');
      return `Add production DevOps configuration for ${target}: non-root multi-stage Dockerfile, Docker Compose with healthchecks, and ${ci}. Preserve existing app behavior and verify configuration checks pass.`;
    },
  },
];
