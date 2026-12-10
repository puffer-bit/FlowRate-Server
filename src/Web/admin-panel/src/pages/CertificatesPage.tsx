import { Alert, Anchor, Button, Group, NumberInput, Stack, Switch, Text, TextInput, Title } from '@mantine/core'
import { useEffect, useState } from 'react'
import { panelCertificateOwner, type AcmeSettings } from '../api/client'
import { useAcmeSettings, useAcmeTerms, useSetAcmeSettings } from '../api/hooks'
import { CertificateSection } from '../components/CertificateSection'
import { PanelIcon } from '../components/PanelIcon'
import { QueryState } from '../components/QueryState'
import { SettingLine } from '../components/SettingLine'

export function CertificatesPage() {
  return (
    <Stack gap="xl">
      <div className="page-heading">
        <div>
          <div className="eyebrow">SERVER</div>
          <Title order={1}>Certificates<span className="heading-dot">.</span></Title>
          <Text c="dimmed" mt={8}>
            The certificate of this panel and the Let's Encrypt account. Each coordinator picks its own certificate in
            its settings.
          </Text>
        </div>
      </div>

      <CertificateSection owner={panelCertificateOwner} />
      <AcmeSection />
    </Stack>
  )
}

function AcmeSection() {
  const settings = useAcmeSettings()
  return (
    <section className="data-section settings-card" aria-label="Let's Encrypt">
      <div className="section-heading">
        <div>
          <Group gap="sm">
            <span className="section-icon"><PanelIcon name="globe" /></span>
            <Title order={3}>Let's Encrypt</Title>
          </Group>
          <Text size="sm" c="dimmed" mt={6} maw={720}>
            The account certificates are issued under, for the panel and every coordinator. Let's Encrypt checks each
            domain over HTTP on port 80: the domain must point at this server and the port be open from the internet.
            The server listens there only while a certificate is being issued.
          </Text>
        </div>
      </div>
      <QueryState query={settings}>
        {value => <AcmeForm settings={value} />}
      </QueryState>
    </section>
  )
}

function AcmeForm({ settings }: { settings: AcmeSettings }) {
  const [email, setEmail] = useState(settings.email ?? '')
  const [useStaging, setUseStaging] = useState(settings.useStaging)
  const [challengePort, setChallengePort] = useState<number>(settings.challengePort)
  const [termsAccepted, setTermsAccepted] = useState(settings.termsAccepted)
  const save = useSetAcmeSettings()
  const terms = useAcmeTerms(useStaging, !settings.termsAccepted || termsAccepted !== settings.termsAccepted)

  useEffect(() => {
    setEmail(settings.email ?? '')
    setUseStaging(settings.useStaging)
    setChallengePort(settings.challengePort)
    setTermsAccepted(settings.termsAccepted)
  }, [settings])

  const changed = email.trim() !== (settings.email ?? '') || useStaging !== settings.useStaging
    || challengePort !== settings.challengePort || termsAccepted !== settings.termsAccepted

  return (
    <>
      {save.error && <Alert color="red" className="settings-card-alert">{save.error.message}</Alert>}
      <div className="settings-rows">
        <SettingLine label="E-mail" changed={email.trim() !== (settings.email ?? '')}
          description="Optional. Let's Encrypt writes here when a certificate is about to expire and was not renewed.">
          <TextInput placeholder="admin@example.com" type="email" value={email} aria-label="E-mail"
            onChange={event => setEmail(event.currentTarget.value)} />
        </SettingLine>
        <SettingLine label="Challenge port" changed={challengePort !== settings.challengePort}
          description="Let's Encrypt always asks on port 80; use another port only behind a forward from 80. 0 turns issuing off.">
          <NumberInput min={0} max={65535} allowDecimal={false} value={challengePort} aria-label="Challenge port"
            onChange={value => setChallengePort(typeof value === 'number' ? value : 0)} />
        </SettingLine>
        <SettingLine label="Staging (test certificates)" changed={useStaging !== settings.useStaging}
          description="Untrusted certificates with high limits, to try the setup without running into the limits of the real one.">
          <Switch checked={useStaging} aria-label="Staging (test certificates)"
            onChange={event => setUseStaging(event.currentTarget.checked)} />
        </SettingLine>
        <SettingLine label="Terms of service" changed={termsAccepted !== settings.termsAccepted}
          description={terms.data?.url
            ? <>Let's Encrypt issues only after its <Anchor href={terms.data.url} target="_blank" rel="noreferrer" size="xs">terms of service</Anchor> are accepted.</>
            : "Let's Encrypt issues only after its terms of service are accepted."}>
          <Switch checked={termsAccepted} aria-label="Accept the terms of service of Let's Encrypt"
            onChange={event => setTermsAccepted(event.currentTarget.checked)} />
        </SettingLine>
      </div>
      {changed && (
        <div className="settings-card-actions">
          <Button loading={save.isPending} onClick={() => save.mutate({
            email: email.trim() || null, useStaging, challengePort, termsAccepted,
          })}>Save</Button>
          <Button variant="default" disabled={save.isPending} onClick={() => {
            setEmail(settings.email ?? '')
            setUseStaging(settings.useStaging)
            setChallengePort(settings.challengePort)
            setTermsAccepted(settings.termsAccepted)
          }}>Cancel</Button>
        </div>
      )}
    </>
  )
}
