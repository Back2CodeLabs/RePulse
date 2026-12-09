# syntax=docker/dockerfile:1
ARG NODE_VERSION=24-alpine

FROM node:${NODE_VERSION} AS build
# Version affichée dans le site (fichier VERSION, passée par docker-build.ps1 / le pipeline)
ARG APP_VERSION=
WORKDIR /app
COPY package.json package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY . .
RUN if [ -n "$APP_VERSION" ]; then npm pkg set version="$APP_VERSION"; fi && npx ng build --configuration production

# nginx non-root (écoute sur 8080)
FROM nginxinc/nginx-unprivileged:1.29-alpine
ENV BACKEND_URL=http://repulse-back:8080
COPY --from=build /app/dist/frontend/browser /usr/share/nginx/html
COPY docker/default.conf.template /etc/nginx/templates/default.conf.template
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=3s --start-period=5s --retries=3 \
  CMD wget -q -O /dev/null http://127.0.0.1:8080/nginx-health || exit 1
