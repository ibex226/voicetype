FROM python:3.12-slim
WORKDIR /app
RUN apt-get update && apt-get install -y --no-install-recommends ffmpeg && rm -rf /var/lib/apt/lists/*
COPY requirements.txt requirements-local.txt ./
ARG LOCAL_WHISPER=0
RUN if [ "$LOCAL_WHISPER" = "1" ]; then pip install --no-cache-dir -r requirements-local.txt; else pip install --no-cache-dir -r requirements.txt; fi
COPY app.py usage.py auth.py mail.py privacy.py dictionary.txt ./
COPY static ./static
RUN useradd --system --uid 10001 --no-create-home vt && mkdir -p /app/data && chown vt /app/data
USER vt
EXPOSE 8787
CMD ["uvicorn", "app:app", "--host", "0.0.0.0", "--port", "8787", "--no-server-header"]
