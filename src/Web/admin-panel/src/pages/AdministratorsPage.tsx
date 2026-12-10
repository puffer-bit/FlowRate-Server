import { ActionIcon, Alert, Badge, Button, Group, Modal, PasswordInput, Stack, Switch, Table, Text, TextInput, Title, Tooltip } from '@mantine/core'
import { useState, type FormEvent } from 'react'
import {
  useAddAdministrator,
  useAdministrators,
  useAuthState,
  usePanelSecurity,
  useRemoveAdministrator,
  useSetPanelSecurity,
} from '../api/hooks'
import { PanelIcon } from '../components/PanelIcon'
import { QueryState } from '../components/QueryState'
import { SettingLine } from '../components/SettingLine'
import { formatAgo, formatDateTime } from '../format'

const passwordMinLength = 10

/** Who may use this panel. Panel administrators are the server's own: no coordinator user or role counts here. */
export function AdministratorsPage() {
  const auth = useAuthState()
  const administrators = useAdministrators()
  const remove = useRemoveAdministrator()
  const [adding, setAdding] = useState(false)
  const me = auth.data?.account
  const now = Date.now()

  return (
    <Stack gap="xl">
      <div className="page-heading">
        <div>
          <div className="eyebrow">SERVER</div>
          <Title order={1}>Administrators<span className="heading-dot">.</span></Title>
          <Text c="dimmed" mt={8}>Who can open this panel. Coordinator users and roles never give access here.</Text>
        </div>
        <Group>
          <Button onClick={() => setAdding(true)}>Add administrator</Button>
        </Group>
      </div>

      <SecuritySection />

      <section className="data-section" aria-label="Administrators list">
        <div className="section-heading">
          <div>
            <Group gap="sm">
              <span className="section-icon"><PanelIcon name="key" /></span>
              <Title order={3}>Administrators</Title>
              {administrators.data && <Badge color="gray" variant="light">{administrators.data.length}</Badge>}
            </Group>
            <Text size="sm" c="dimmed" mt={6}>Everyone here has full access. Removing an administrator signs out its browsers.</Text>
          </div>
        </div>
        {remove.error && <Alert color="red" mb="sm">{remove.error.message}</Alert>}
        <QueryState query={administrators}>
          {list => (
            <Table.ScrollContainer minWidth={620}>
              <Table>
                <Table.Thead>
                  <Table.Tr>
                    <Table.Th>Username</Table.Th>
                    <Table.Th>One-time codes</Table.Th>
                    <Table.Th>Added</Table.Th>
                    <Table.Th>Last sign-in</Table.Th>
                    <Table.Th />
                  </Table.Tr>
                </Table.Thead>
                <Table.Tbody>
                  {list.map(account => {
                    const isMe = account.id === me?.id
                    return (
                      <Table.Tr key={account.id}>
                        <Table.Td>
                          <Group gap={8} wrap="nowrap">
                            <span className="account-avatar">{account.username.slice(0, 1).toUpperCase()}</span>
                            <Text size="sm" fw={600}>{account.username}</Text>
                            {isMe && <Badge size="xs" variant="light">you</Badge>}
                          </Group>
                        </Table.Td>
                        <Table.Td>
                          <Badge variant="light" color={account.hasTwoFactor ? 'green' : 'gray'}>{account.hasTwoFactor ? 'on' : 'off'}</Badge>
                        </Table.Td>
                        <Table.Td><Text size="sm">{formatDateTime(account.createdAt)}</Text></Table.Td>
                        <Table.Td><Text size="sm">{account.lastLoginAt ? formatAgo(account.lastLoginAt, now) : 'never'}</Text></Table.Td>
                        <Table.Td>
                          {!isMe && (
                            <Tooltip label={`Remove ${account.username}`}>
                              <ActionIcon variant="subtle" color="red" aria-label={`Remove ${account.username}`}
                                loading={remove.isPending && remove.variables === account.id}
                                onClick={() => {
                                  if (window.confirm(`Remove administrator ${account.username}? Their browsers are signed out at once.`))
                                    remove.mutate(account.id)
                                }}>
                                <PanelIcon name="close" size={16} />
                              </ActionIcon>
                            </Tooltip>
                          )}
                        </Table.Td>
                      </Table.Tr>
                    )
                  })}
                </Table.Tbody>
              </Table>
            </Table.ScrollContainer>
          )}
        </QueryState>
      </section>

      <Modal opened={adding} onClose={() => setAdding(false)} title={<Title order={4}>Add administrator</Title>}>
        {adding && <AddAdministratorForm onDone={() => setAdding(false)} />}
      </Modal>
    </Stack>
  )
}

function SecuritySection() {
  const auth = useAuthState()
  const security = usePanelSecurity()
  const save = useSetPanelSecurity()
  const hasCodes = auth.data?.account?.hasTwoFactor ?? false
  const required = security.data?.requiresTwoFactor ?? false
  // Only someone with codes turns the requirement on, so it never locks out the one who sets it
  const blocked = !required && !hasCodes

  return (
    <section className="data-section settings-card" aria-label="Panel security">
      <div className="section-heading">
        <div>
          <Group gap="sm">
            <span className="section-icon"><PanelIcon name="shield" /></span>
            <Title order={3}>Security</Title>
          </Group>
          <Text size="sm" c="dimmed" mt={6}>Settings of the orchestrator for every panel administrator.</Text>
        </div>
      </div>
      {save.error && <Alert color="red" className="settings-card-alert">{save.error.message}</Alert>}
      <div className="settings-rows">
        <SettingLine label="Require one-time codes"
          description={<>
            Every administrator logs in with a code from an authenticator app as well as the password. Those without
            codes are signed out now and set them up at their next login.
          </>}
          hint={blocked ? <Text span size="xs" c="orange">Turn on one-time codes for your own account first (account menu → Account settings).</Text> : undefined}>
          <Switch size="md" checked={required} disabled={security.isPending || blocked || save.isPending}
            aria-label="Require one-time codes"
            onChange={event => {
              const next = event.currentTarget.checked
              if (next && !window.confirm('Require one-time codes for every administrator? Those without codes are signed out now.'))
                return
              save.mutate({ requiresTwoFactor: next })
            }} />
        </SettingLine>
      </div>
    </section>
  )
}

function AddAdministratorForm({ onDone }: { onDone: () => void }) {
  const [username, setUsername] = useState('')
  const [password, setPassword] = useState('')
  const [repeat, setRepeat] = useState('')
  const add = useAddAdministrator()
  const ready = username.trim().length >= 3 && password.length >= passwordMinLength && password === repeat

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (ready) add.mutate({ username: username.trim(), password }, { onSuccess: onDone })
  }

  return (
    <form onSubmit={submit}>
      <Stack gap="sm">
        <Text size="sm" c="dimmed">
          The new administrator gets full access to the panel. Give them the password in person; they can change it
          and set up one-time codes in their account settings.
        </Text>
        {add.error && <Alert color="red">{add.error.message}</Alert>}
        <TextInput label="Username" autoComplete="off" autoFocus value={username}
          onChange={event => setUsername(event.currentTarget.value)}
          description="3 to 32 letters, digits, dots, dashes or underscores" />
        <PasswordInput label="Password" autoComplete="new-password" value={password}
          onChange={event => setPassword(event.currentTarget.value)} description={`At least ${passwordMinLength} characters`} />
        <PasswordInput label="Repeat the password" autoComplete="new-password" value={repeat}
          onChange={event => setRepeat(event.currentTarget.value)}
          error={repeat.length > 0 && repeat !== password ? 'The passwords differ' : undefined} />
        <Group justify="flex-end" mt="xs">
          <Button variant="default" onClick={onDone}>Cancel</Button>
          <Button type="submit" disabled={!ready} loading={add.isPending}>Add</Button>
        </Group>
      </Stack>
    </form>
  )
}
