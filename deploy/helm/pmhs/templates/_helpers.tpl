{{- define "pmhs.nama" -}}{{ .Release.Name }}{{- end -}}

{{- define "pmhs.label" -}}
app.kubernetes.io/name: pmhs
app.kubernetes.io/instance: {{ .Release.Name }}
app.kubernetes.io/version: {{ .Chart.AppVersion | quote }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
helm.sh/chart: {{ .Chart.Name }}-{{ .Chart.Version }}
{{- end -}}

{{- define "pmhs.imejApi" -}}{{ .Values.image.api.repository }}:{{ .Values.image.api.tag | default .Chart.AppVersion }}{{- end -}}
{{- define "pmhs.imejWeb" -}}{{ .Values.image.web.repository }}:{{ .Values.image.web.tag | default .Chart.AppVersion }}{{- end -}}

{{/* Environment shared by every API container: plain settings from the ConfigMap, secrets from the existing Secret. */}}
{{- define "pmhs.envApi" -}}
envFrom:
  - configMapRef:
      name: {{ include "pmhs.nama" . }}-konfigurasi
  - secretRef:
      name: {{ .Values.rahsia.namaSediaAda }}
{{- end -}}
