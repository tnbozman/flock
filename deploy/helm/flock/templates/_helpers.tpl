{{- define "flock.name" -}}
{{- default .Chart.Name .Values.nameOverride | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{- define "flock.fullname" -}}
{{- if .Values.fullnameOverride -}}
{{- .Values.fullnameOverride | trunc 63 | trimSuffix "-" -}}
{{- else if contains .Chart.Name .Release.Name -}}
{{- .Release.Name | trunc 63 | trimSuffix "-" -}}
{{- else -}}
{{- printf "%s-%s" .Release.Name .Chart.Name | trunc 63 | trimSuffix "-" -}}
{{- end -}}
{{- end -}}

{{- define "flock.labels" -}}
helm.sh/chart: {{ printf "%s-%s" .Chart.Name .Chart.Version | replace "+" "_" }}
app.kubernetes.io/part-of: flock
app.kubernetes.io/managed-by: {{ .Release.Service }}
app.kubernetes.io/version: {{ .Chart.AppVersion | quote }}
{{- end -}}

{{- define "flock.selectorLabels" -}}
app.kubernetes.io/name: {{ include "flock.name" . }}
app.kubernetes.io/instance: {{ .Release.Name }}
app.kubernetes.io/component: host
{{- end -}}

{{- define "flock.trivySelectorLabels" -}}
app.kubernetes.io/name: {{ include "flock.name" . }}
app.kubernetes.io/instance: {{ .Release.Name }}
app.kubernetes.io/component: trivy
{{- end -}}

{{- define "flock.image" -}}
{{- if .Values.image.digest -}}
{{ .Values.image.repository }}@{{ .Values.image.digest }}
{{- else -}}
{{ .Values.image.repository }}:{{ .Values.image.tag | default .Chart.AppVersion }}
{{- end -}}
{{- end -}}

{{- define "flock.serviceAccountName" -}}
{{- if .Values.serviceAccount.create -}}
{{- default (include "flock.fullname" .) .Values.serviceAccount.name -}}
{{- else -}}
{{- default "default" .Values.serviceAccount.name -}}
{{- end -}}
{{- end -}}

{{- define "flock.trivySecret" -}}
{{- default (printf "%s-trivy" (include "flock.fullname" .)) .Values.trivy.existingSecret -}}
{{- end -}}

{{/* The environment every flock container gets: database, identity, gateway, Trivy, OTLP, extras. */}}
{{- define "flock.env" -}}
- name: ConnectionStrings__Flock
  valueFrom:
    secretKeyRef:
      name: {{ .Values.database.existingSecret }}
      key: {{ .Values.database.existingSecretKey }}
- name: Database__Provider
  value: {{ .Values.database.provider | quote }}
{{- range $provider, $settings := .Values.identity.providers }}
{{- range $key, $value := $settings }}
- name: Identity__Providers__{{ $provider }}__{{ $key }}
  value: {{ $value | quote }}
{{- end }}
{{- end }}
{{- if .Values.gateway.publicBaseUrl }}
- name: Gateway__PublicBaseUrl
  value: {{ .Values.gateway.publicBaseUrl | quote }}
{{- end }}
{{- if .Values.trivy.enabled }}
- name: Advisories__Trivy__Server
  value: {{ printf "http://%s-trivy:4954" (include "flock.fullname" .) | quote }}
- name: TRIVY_TOKEN
  valueFrom:
    secretKeyRef:
      name: {{ include "flock.trivySecret" . }}
      key: token
{{- end }}
{{- if .Values.metrics.otlpEndpoint }}
- name: OTEL_EXPORTER_OTLP_ENDPOINT
  value: {{ .Values.metrics.otlpEndpoint | quote }}
{{- end }}
{{- range $name, $value := .Values.env }}
- name: {{ $name }}
  value: {{ $value | quote }}
{{- end }}
{{- end -}}

{{- define "flock.agentSelectorLabels" -}}
app.kubernetes.io/name: {{ include "flock.name" . }}
app.kubernetes.io/instance: {{ .Release.Name }}
app.kubernetes.io/component: agent
{{- end -}}

{{- define "flock.agentImage" -}}
{{- if .Values.agent.image.digest -}}
{{ .Values.agent.image.repository }}@{{ .Values.agent.image.digest }}
{{- else -}}
{{ .Values.agent.image.repository }}:{{ .Values.agent.image.tag | default .Chart.AppVersion }}
{{- end -}}
{{- end -}}
