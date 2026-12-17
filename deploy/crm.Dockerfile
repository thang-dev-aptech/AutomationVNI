FROM node:24-bookworm-slim AS frontend
WORKDIR /crm
COPY CrmApp/package.json CrmApp/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY CrmApp/ ./
ARG VITE_AUTO_URL=""
ENV VITE_AUTO_URL=$VITE_AUTO_URL
ARG VITE_ZALO_EXTENSION_ID=""
ENV VITE_ZALO_EXTENSION_ID=$VITE_ZALO_EXTENSION_ID
ARG VITE_ZALO_EXTENSION_STORE_URL=""
ENV VITE_ZALO_EXTENSION_STORE_URL=$VITE_ZALO_EXTENSION_STORE_URL
RUN npm exec -- vite build

FROM nginx:1.27-alpine
COPY --from=frontend /crm/dist /usr/share/nginx/html
COPY deploy/crm-nginx.conf /etc/nginx/conf.d/default.conf
