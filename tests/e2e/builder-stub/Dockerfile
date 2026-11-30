# The AI stub of the App Builder's browser checks (server.js): docker build -t matos-e2e-aistub:local tests/e2e/builder-stub
FROM node:24-alpine
WORKDIR /app
COPY server.js ./
RUN echo '{"type":"module"}' > package.json
ENV PORT=8080
EXPOSE 8080
USER node
CMD ["node", "server.js"]
