import { ActionIcon, Alert, Badge, Button, Code, Divider, Group, Menu, Modal, PasswordInput, PinInput, Stack, Table, Text, Title, Tooltip } from '@mantine/core'
import { useState, type FormEvent } from 'react'
import { useNavigate } from 'react-router'
import type { PanelAccount, PanelSession, PanelTwoFactorOffer } from '../api/client'
import {
  useAuthState,
  useChangeOwnPassword,
  useConfirmOwnTwoFactor,
  useDisableOwnTwoFactor,
  useEndOwnSession,
  useLogout,
  useOfferOwnTwoFactor,
  useOwnSessions,
} from '../api/hooks'
import { formatAgo, formatDateTime } from '../format'
import { PanelIcon } from './PanelIcon'
import { QrCode } from './QrCode'
import { QueryState } from './QueryState'

const passwordMinLength = 10

/** The signed-in administrator in the top bar: account settings, administrators, sign out. */
export function AccountMenu() {
  const auth = useAuthState()
  const logout = useLogout()
  const navigate = useNavigate()
  const [open, setOpen] = useState(false)
  const account = auth.data?.account
  if (!account) return null

  return (
    <>
      <Menu position="bottom-end" width={220}>
        <Menu.Target>
          <Tooltip label="Your panel account">
            <button type="button" className="account-button" aria-label={`Account ${account.username}`}>
              <span className="account-avatar">{account.username.slice(0, 1).toUpperCase()}</span>
              <span className="account-name">{account.username}</span>
            </button>
          </Tooltip>
        </Menu.Target>
        <Menu.Dropdown>
          <Menu.Label>Signed in as {account.username}</Menu.Label>
          <Menu.Item leftSection={<PanelIcon name="user" size={16} />} onClick={() => setOpen(true)}>Account settings</Menu.Item>
          <Menu.Item leftSection={<PanelIcon name="key" size={16} />} onClick={() => navigate('/administrators')}>Administrators</Menu.Item>
          <Menu.Divider />
          <Menu.Item color="red" leftSection={<PanelIcon name="logout" size={16} />} onClick={() => logout.mutate()}>Sign out</Menu.Item>
        </Menu.Dropdown>
      </Menu>
      <Modal opened={open} onClose={() => setOpen(false)} title={<Title order={4}>Account settings</Title>} size="lg">
        {open && <AccountSettings account={account} requiresTwoFactor={auth.data?.requiresTwoFactor ?? false} />}
      </Modal>
    </>
  )
}

function AccountSettings({ account, requiresTwoFactor }: { account: PanelAccount, requiresTwoFactor: boolean }) {
  return (
    <Stack gap="lg">
      <PasswordSection />
      <Divider />
      <TwoFactorSection account={account} requiresTwoFactor={requiresTwoFactor} />
      <Divider />
      <SessionsSection />
    </Stack>
  )
}

function PasswordSection() {
  const [current, setCurrent] = useState('')
  const [next, setNext] = useState('')
  const [repeat, setRepeat] = useState('')
  const [done, setDone] = useState(false)
  const change = useChangeOwnPassword()
  const ready = current.length > 0 && next.length >= passwordMinLength && next === repeat

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (!ready) return
    setDone(false)
    change.mutate({ current, next }, {
      onSuccess: () => {
        setCurrent('')
        setNext('')
        setRepeat('')
        setDone(true)
      },
    })
  }

  return (
    <form onSubmit={submit}>
      <Stack gap="xs">
        <Title order={5}>Password</Title>
        <Text size="sm" c="dimmed">Changing it signs out every other browser of this account.</Text>
        {change.error && <Alert color="red">{change.error.message}</Alert>}
        {done && <Alert color="green">Password changed. Other browsers were signed out.</Alert>}
        <PasswordInput label="Current password" autoComplete="current-password" value={current}
          onChange={event => setCurrent(event.currentTarget.value)} />
        <Group grow align="flex-start">
          <PasswordInput label="New password" autoComplete="new-password" value={next}
            onChange={event => setNext(event.currentTarget.value)} description={`At least ${passwordMinLength} characters`} />
          <PasswordInput label="Repeat" autoComplete="new-password" value={repeat}
            onChange={event => setRepeat(event.currentTarget.value)}
            error={repeat.length > 0 && repeat !== next ? 'The passwords differ' : undefined} />
        </Group>
        <Group justify="flex-end">
          <Button type="submit" disabled={!ready} loading={change.isPending}>Change password</Button>
        </Group>
      </Stack>
    </form>
  )
}

function TwoFactorSection({ account, requiresTwoFactor }: { account: PanelAccount, requiresTwoFactor: boolean }) {
  const [offer, setOffer] = useState<PanelTwoFactorOffer | null>(null)
  const [code, setCode] = useState('')
  const [disabling, setDisabling] = useState(false)
  const start = useOfferOwnTwoFactor()
  const confirm = useConfirmOwnTwoFactor()
  const disable = useDisableOwnTwoFactor()
  const error = start.error ?? confirm.error ?? disable.error
  const reset = () => {
    setOffer(null)
    setDisabling(false)
    setCode('')
  }

  return (
    <Stack gap="xs">
      <Group gap="xs">
        <Title order={5}>One-time codes</Title>
        <Badge variant="light" color={account.hasTwoFactor ? 'green' : 'gray'}>{account.hasTwoFactor ? 'on' : 'off'}</Badge>
        {requiresTwoFactor && <Badge variant="outline" color="flowrate">required by the server</Badge>}
      </Group>
      {error && <Alert color="red">{error.message}</Alert>}

      {account.hasTwoFactor && !disabling && (
        <Group justify="space-between" wrap="nowrap">
          <Text size="sm">Every login asks for a code from your authenticator app.</Text>
          <Tooltip label="The server requires codes for every administrator" disabled={!requiresTwoFactor}>
            <Button variant="subtle" color="red" disabled={requiresTwoFactor} onClick={() => setDisabling(true)}>Turn off</Button>
          </Tooltip>
        </Group>
      )}

      {account.hasTwoFactor && disabling && (
        <Stack gap="xs">
          <Text size="sm">Enter a current code to turn codes off.</Text>
          <Group>
            <PinInput length={6} type="number" oneTimeCode autoFocus value={code} onChange={setCode} aria-label="Code" />
            <Button color="red" disabled={code.length !== 6} loading={disable.isPending}
              onClick={() => disable.mutate(code, { onSuccess: reset })}>Turn off</Button>
            <Button variant="subtle" onClick={reset}>Cancel</Button>
          </Group>
        </Stack>
      )}

      {!account.hasTwoFactor && !offer && (
        <Group justify="space-between" wrap="nowrap">
          <Text size="sm">Codes from an authenticator app, such as Aegis, Google Authenticator or 1Password.</Text>
          <Button variant="default" loading={start.isPending} onClick={() => start.mutate(undefined, { onSuccess: setOffer })}>
            Set up
          </Button>
        </Group>
      )}

      {!account.hasTwoFactor && offer && (
        <Stack gap="xs">
          <Text size="sm">
            Scan the code with your authenticator app, or type the secret into it, then enter the code it shows.
            Codes are asked for only after this.
          </Text>
          <Group align="flex-start" wrap="nowrap">
            <QrCode value={offer.uri} />
            <Stack gap={4}>
              <Text size="xs" c="dimmed">Secret</Text>
              <Code>{offer.secret.match(/.{1,4}/g)?.join(' ')}</Code>
            </Stack>
          </Group>
          <Group>
            <PinInput length={6} type="number" oneTimeCode value={code} onChange={setCode} aria-label="Code" />
            <Button disabled={code.length !== 6} loading={confirm.isPending}
              onClick={() => confirm.mutate(code, { onSuccess: reset })}>Turn on</Button>
            <Button variant="subtle" onClick={reset}>Cancel</Button>
          </Group>
        </Stack>
      )}
    </Stack>
  )
}

function SessionsSection() {
  const sessions = useOwnSessions(true)
  const end = useEndOwnSession()
  const now = Date.now()

  return (
    <Stack gap="xs">
      <Title order={5}>Signed-in browsers</Title>
      <Text size="sm" c="dimmed">A browser stays signed in for 7 days after it was last used, 30 days at most.</Text>
      {end.error && <Alert color="red">{end.error.message}</Alert>}
      <QueryState query={sessions}>
        {list => (
          <Table.ScrollContainer minWidth={520}>
            <Table>
              <Table.Thead>
                <Table.Tr>
                  <Table.Th>Browser</Table.Th>
                  <Table.Th>Address</Table.Th>
                  <Table.Th>Last used</Table.Th>
                  <Table.Th />
                </Table.Tr>
              </Table.Thead>
              <Table.Tbody>
                {list.map(session => (
                  <Table.Tr key={session.id}>
                    <Table.Td>
                      <Group gap={6} wrap="nowrap">
                        <Text size="sm">{browserName(session)}</Text>
                        {session.isCurrent && <Badge size="xs" variant="light">this browser</Badge>}
                      </Group>
                      <Text size="xs" c="dimmed">Signed in {formatDateTime(session.createdAt)}</Text>
                    </Table.Td>
                    <Table.Td><Text size="sm" ff="monospace">{session.address ?? '—'}</Text></Table.Td>
                    <Table.Td><Text size="sm">{formatAgo(session.lastUsedAt, now)}</Text></Table.Td>
                    <Table.Td>
                      {!session.isCurrent && (
                        <Tooltip label="Sign this browser out">
                          <ActionIcon variant="subtle" color="red" aria-label="Sign out" loading={end.isPending && end.variables === session.id}
                            onClick={() => end.mutate(session.id)}>
                            <PanelIcon name="close" size={16} />
                          </ActionIcon>
                        </Tooltip>
                      )}
                    </Table.Td>
                  </Table.Tr>
                ))}
              </Table.Tbody>
            </Table>
          </Table.ScrollContainer>
        )}
      </QueryState>
    </Stack>
  )
}

/** A short name from the user agent: browser and system, enough to tell sessions apart. */
function browserName(session: PanelSession) {
  const agent = session.userAgent ?? ''
  const browser = /Edg\//.test(agent) ? 'Edge' : /Firefox\//.test(agent) ? 'Firefox' : /Chrome\//.test(agent) ? 'Chrome'
    : /Safari\//.test(agent) ? 'Safari' : 'Browser'
  const system = /Windows/.test(agent) ? 'Windows' : /Android/.test(agent) ? 'Android' : /iPhone|iPad/.test(agent) ? 'iOS'
    : /Mac OS X/.test(agent) ? 'macOS' : /Linux/.test(agent) ? 'Linux' : null
  return system ? `${browser} on ${system}` : browser
}
