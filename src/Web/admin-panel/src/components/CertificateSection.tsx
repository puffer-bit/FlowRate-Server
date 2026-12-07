import { Alert, Badge, Button, Code, FileInput, Group, SegmentedControl, Stack, Text, TextInput, Title } from '@mantine/core'
import { useEffect, useState } from 'react'
import { panelCertificateOwner, type CertificateSource, type CertificateState } from '../api/client'
import { useCertificate, useChooseCertificate, useIssueCertificate, useUploadCertificate } from '../api/hooks'
import { formatDateTime } from '../format'
import { PanelIcon } from './PanelIcon'
import { QueryState } from './QueryState'

const sources: { value: CertificateSource, label: string }[] = [
  { value: 'Default', label: 'Default' },
  { value: 'Files', label: 'Files on server' },
  { value: 'Uploaded', label: 'Upload' },
  { value: 'Acme', label: "Let's Encrypt" },
]

const dayMs = 24 * 60 * 60 * 1000

/**
 * The TLS certificate of the panel or of a coordinator: what is presented now and where it comes from. A change
 * applies to new connections at once.
 */
export function CertificateSection({ owner }: { owner: string }) {
  const certificate = useCertificate(owner)
  const isPanel = owner === panelCertificateOwner

  return (
    <section className="data-section" aria-label="Certificate">
      <div className="section-heading">
        <div>
          <Group gap="sm">
            <span className="section-icon"><PanelIcon name="shield" /></span>
            <Title order={3}>Certificate</Title>
          </Group>
          <Text size="sm" c="dimmed" mt={6}>
            {isPanel
              ? 'The certificate browsers see when they open this panel. Coordinators left on Default use it too.'
              : 'The certificate clients see when they connect. Default uses the certificate of the panel.'}
            {' '}A new one applies to new connections at once, without a restart.
          </Text>
        </div>
      </div>
      <QueryState query={certificate}>
        {state => <CertificateEditor key={state.owner} state={state} isPanel={isPanel} />}
      </QueryState>
    </section>
  )
}

function CertificateEditor({ state, isPanel }: { state: CertificateState, isPanel: boolean }) {
  const owner = state.owner
  const [source, setSource] = useState<CertificateSource>(state.source)
  const [domain, setDomain] = useState(state.domain ?? '')
  const [certificatePath, setCertificatePath] = useState(state.certificatePath ?? '')
  const [keyPath, setKeyPath] = useState(state.keyPath ?? '')
  const [certificateFile, setCertificateFile] = useState<File | null>(null)
  const [keyFile, setKeyFile] = useState<File | null>(null)

  const choose = useChooseCertificate(owner)
  const upload = useUploadCertificate(owner)
  const issue = useIssueCertificate(owner)

  // A saved change comes back as the new state
  useEffect(() => {
    setSource(state.source)
    setDomain(state.domain ?? '')
    setCertificatePath(state.certificatePath ?? '')
    setKeyPath(state.keyPath ?? '')
  }, [state.source, state.domain, state.certificatePath, state.keyPath])

  const error = choose.error ?? upload.error ?? issue.error
  const domainChanged = isPanel && domain.trim().toLowerCase() !== (state.domain ?? '')
  const pathsChanged = certificatePath.trim() !== (state.certificatePath ?? '') || keyPath.trim() !== (state.keyPath ?? '')
  const changed = source !== state.source || domainChanged || (source === 'Files' && pathsChanged)
  const busy = choose.isPending || upload.isPending || issue.isPending

  const save = () => {
    upload.reset()
    issue.reset()
    choose.mutate({
      source,
      domain: isPanel ? domain.trim() || null : undefined,
      certificatePath: source === 'Files' ? certificatePath.trim() : null,
      keyPath: source === 'Files' ? keyPath.trim() : null,
    })
  }

  const send = () => {
    if (!certificateFile || !keyFile) return
    choose.reset()
    issue.reset()
    upload.mutate({ certificate: certificateFile, key: keyFile }, {
      onSuccess: () => { setCertificateFile(null); setKeyFile(null) },
    })
  }

  return (
    <Stack gap="md">
      {error && <Alert color="red">{error.message}</Alert>}
      <PresentedCertificate state={state} />

      {isPanel && (
        <TextInput label="Domain of the panel" placeholder="panel.example.com" maw={420} value={domain}
          onChange={event => setDomain(event.currentTarget.value)}
          description="The address the panel is opened by; Let's Encrypt issues for it and the certificate is checked against it." />
      )}
      {!isPanel && (
        <Text size="sm" c="dimmed">
          Domain: {state.domain ? <Code>{state.domain}</Code> : 'not set'} — the public address in the General
          section above; Let's Encrypt issues for it.
        </Text>
      )}

      <div>
        <Text fw={600} size="sm" mb={6}>Source</Text>
        <SegmentedControl data={sources} value={source} disabled={busy}
          onChange={value => setSource(value as CertificateSource)} />
        <Text size="xs" c="dimmed" mt={6}>{describeSource(source, isPanel)}</Text>
      </div>

      {source === 'Files' && (
        <Group align="flex-end" wrap="wrap">
          <TextInput label="Certificate (PEM, with the chain)" placeholder="/etc/letsencrypt/live/example.com/fullchain.pem"
            w={420} value={certificatePath} onChange={event => setCertificatePath(event.currentTarget.value)} />
          <TextInput label="Private key (PEM)" placeholder="/etc/letsencrypt/live/example.com/privkey.pem"
            w={420} value={keyPath} onChange={event => setKeyPath(event.currentTarget.value)} />
        </Group>
      )}

      {changed && (
        <Group>
          <Button onClick={save} loading={choose.isPending} disabled={busy && !choose.isPending}>Apply</Button>
          <Button variant="default" disabled={busy} onClick={() => {
            setSource(state.source)
            setDomain(state.domain ?? '')
            setCertificatePath(state.certificatePath ?? '')
            setKeyPath(state.keyPath ?? '')
          }}>Cancel</Button>
        </Group>
      )}

      {source === 'Uploaded' && !changed && (
        <Group align="flex-end" wrap="wrap">
          <FileInput label="Certificate (PEM, with the chain)" placeholder="fullchain.pem" w={260} clearable
            accept=".pem,.crt,.cer" value={certificateFile} onChange={setCertificateFile} />
          <FileInput label="Private key (PEM)" placeholder="privkey.pem" w={260} clearable
            accept=".pem,.key" value={keyFile} onChange={setKeyFile} />
          <Button onClick={send} loading={upload.isPending} disabled={!certificateFile || !keyFile || (busy && !upload.isPending)}>
            Upload
          </Button>
        </Group>
      )}
      {source === 'Uploaded' && changed && (
        <Text size="xs" c="dimmed">Apply to switch to the files uploaded before, or upload new ones after applying.</Text>
      )}

      {state.source === 'Acme' && source === 'Acme' && !changed && <AcmeStatus state={state} busy={busy}
        issuing={issue.isPending} onIssue={() => { choose.reset(); upload.reset(); issue.mutate() }} />}
    </Stack>
  )
}

function PresentedCertificate({ state }: { state: CertificateState }) {
  const info = state.certificate
  const left = new Date(info.notAfter).getTime() - Date.now()
  const expired = left <= 0
  const expiring = !expired && left < 30 * dayMs

  return (
    <div className="certificate-card">
      <Group gap="xs" mb={6} wrap="wrap">
        <Text fw={600} size="sm">Presented now</Text>
        {state.inherited === 'panel' && <Badge variant="light" color="gray">certificate of the panel</Badge>}
        {state.inherited === 'server' && <Badge variant="light" color="gray">server default</Badge>}
        {info.isSelfSigned && <Badge variant="light" color="orange">self-signed</Badge>}
        {expired && <Badge variant="light" color="red">expired</Badge>}
        {expiring && <Badge variant="light" color="orange">expires in {Math.ceil(left / dayMs)} d</Badge>}
        {state.domain && !state.coversDomain && <Badge variant="light" color="red">not valid for {state.domain}</Badge>}
      </Group>
      {state.isFallback && (
        <Alert color={state.loadError ? 'red' : 'yellow'} mb="sm">
          {state.loadError
            ? <>The chosen certificate could not be loaded, so the default one is presented: {state.loadError}</>
            : <>No certificate from the chosen source yet; the default one is presented until there is.</>}
        </Alert>
      )}
      <dl className="certificate-facts">
        <dt>Subject</dt><dd>{info.subject}</dd>
        <dt>Issuer</dt><dd>{info.issuer}</dd>
        <dt>Valid for</dt><dd>{info.names.length > 0 ? info.names.join(', ') : '—'}</dd>
        <dt>Valid</dt><dd>{formatDateTime(info.notBefore)} — {formatDateTime(info.notAfter)}</dd>
        <dt>SHA-256</dt><dd><Code className="certificate-fingerprint">{info.fingerprint}</Code></dd>
      </dl>
    </div>
  )
}

function AcmeStatus({ state, busy, issuing, onIssue }: {
  state: CertificateState, busy: boolean, issuing: boolean, onIssue: () => void
}) {
  const acme = state.acme
  return (
    <Stack gap={6}>
      <Group gap="sm">
        <Button onClick={onIssue} loading={issuing || acme.isIssuing} disabled={busy && !issuing}>
          {state.isFallback ? 'Issue certificate' : 'Renew now'}
        </Button>
        {acme.renewsAt && <Text size="sm" c="dimmed">Renews by itself on {formatDateTime(acme.renewsAt)}.</Text>}
      </Group>
      {issuing && <Text size="xs" c="dimmed">Let's Encrypt checks the domain; this takes up to a minute or two.</Text>}
      {acme.lastAttemptAt && (
        <Text size="xs" c={acme.lastError ? 'red' : 'dimmed'}>
          Last attempt {formatDateTime(acme.lastAttemptAt)}{acme.lastError ? `: ${acme.lastError}` : ', issued.'}
        </Text>
      )}
    </Stack>
  )
}

function describeSource(source: CertificateSource, isPanel: boolean) {
  switch (source) {
    case 'Default':
      return isPanel
        ? 'Certificate:Path and Certificate:KeyPath of the configuration, else a self-signed one the server made.'
        : 'The certificate of the panel.'
    case 'Files':
      return 'PEM files on the server, read by the server process. Reloaded within an hour when they change, as certbot renews them.'
    case 'Uploaded':
      return 'PEM files sent from this browser and kept in the certificates directory of the server.'
    case 'Acme':
      return "Issued and renewed by Let's Encrypt for the domain. The domain must point at this server and port 80 be open; see the ACME settings on the Certificates page."
  }
}
