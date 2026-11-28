import { Alert, Button, Code, Group, Loader, PasswordInput, PinInput, Stack, Text, TextInput, Title } from '@mantine/core'
import { useQueryClient } from '@tanstack/react-query'
import { useEffect, useState, type FormEvent, type ReactNode } from 'react'
import { onUnauthorized, queryKeys, type PanelLoginResponse } from '../api/client'
import { useAuthState, useCompleteTwoFactorSetupLogin, useLogin, useSetUpPanel } from '../api/hooks'
import { QrCode } from './QrCode'

const passwordMinLength = 10

/**
 * Shows the panel only to a signed-in administrator: the first setup while there is none, else the login. Panel
 * accounts are the server's own; coordinator users cannot log in here.
 */
export function AuthGate({ children }: { children: ReactNode }) {
  const queryClient = useQueryClient()
  const state = useAuthState()

  // A request answered 401: the session ended elsewhere, so the gate asks again
  useEffect(() => onUnauthorized(() => {
    void queryClient.invalidateQueries({ queryKey: queryKeys.authState })
  }), [queryClient])

  if (state.isPending)
    return <AuthScreen><Group justify="center" py="xl"><Loader size="sm" /></Group></AuthScreen>
  if (state.isError)
    return (
      <AuthScreen title="The panel cannot be reached" subtitle="The server did not answer. It may be starting or stopped.">
        <Button onClick={() => { void state.refetch() }} loading={state.isFetching}>Try again</Button>
      </AuthScreen>
    )
  if (state.data.setupRequired)
    return <SetupForm />
  if (!state.data.account)
    return <LoginForm />
  return <>{children}</>
}

function AuthScreen({ title, subtitle, children }: { title?: string, subtitle?: ReactNode, children: ReactNode }) {
  return (
    <div className="auth-screen">
      <div className="auth-card">
        <div className="auth-brand">
          <img className="brand-mark" src={`${import.meta.env.BASE_URL}app-icon.svg`} alt="" />
          <span className="brand-text">FlowRate<span className="brand-subtitle">SERVER CONSOLE</span></span>
        </div>
        {title && <Title order={2} className="auth-title">{title}</Title>}
        {subtitle && <Text size="sm" c="dimmed" mt={6} mb="lg">{subtitle}</Text>}
        {children}
      </div>
    </div>
  )
}

function SetupForm() {
  const [code, setCode] = useState('')
  const [username, setUsername] = useState('')
  const [password, setPassword] = useState('')
  const [repeat, setRepeat] = useState('')
  const setUp = useSetUpPanel()
  const mismatch = repeat.length > 0 && repeat !== password
  const ready = code.trim().length > 0 && username.trim().length >= 3 && password.length >= passwordMinLength
    && password === repeat

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (ready) setUp.mutate({ code, username: username.trim(), password })
  }

  return (
    <AuthScreen title="Create the first administrator"
      subtitle="Nobody can use this panel yet. The account you create here manages the whole server.">
      <form onSubmit={submit}>
        <Stack gap="sm">
          {setUp.error && <Alert color="red">{setUp.error.message}</Alert>}
          <TextInput label="Setup code" placeholder="XXXX-XXXX-XXXX" autoComplete="off" autoFocus
            value={code} onChange={event => setCode(event.currentTarget.value)}
            description={<>The server writes it to its log on every start until an administrator exists:{' '}
              <Code>docker compose logs server | grep &quot;setup code&quot;</Code></>} />
          <TextInput label="Username" autoComplete="username" value={username}
            onChange={event => setUsername(event.currentTarget.value)}
            description="3 to 32 letters, digits, dots, dashes or underscores" />
          <PasswordInput label="Password" autoComplete="new-password" value={password}
            onChange={event => setPassword(event.currentTarget.value)}
            description={`At least ${passwordMinLength} characters`} />
          <PasswordInput label="Repeat the password" autoComplete="new-password" value={repeat}
            onChange={event => setRepeat(event.currentTarget.value)}
            error={mismatch ? 'The passwords differ' : undefined} />
          <Button type="submit" size="sm" mt="xs" disabled={!ready} loading={setUp.isPending}>
            Create and sign in
          </Button>
        </Stack>
      </form>
    </AuthScreen>
  )
}

type LoginStep =
  | { kind: 'password' }
  | { kind: 'code' }
  | { kind: 'setup', ticket: string, secret: string, uri: string }

function LoginForm() {
  const [username, setUsername] = useState('')
  const [password, setPassword] = useState('')
  const [code, setCode] = useState('')
  const [step, setStep] = useState<LoginStep>({ kind: 'password' })
  const [message, setMessage] = useState<string | null>(null)
  const login = useLogin()
  const completeSetup = useCompleteTwoFactorSetupLogin()
  const pending = login.isPending || completeSetup.isPending
  const error = message ?? (login.error ?? completeSetup.error)?.message ?? null

  const handle = (result: PanelLoginResponse) => {
    setCode('')
    switch (result.status) {
      case 'SignedIn':
        setMessage(null)
        break
      case 'TwoFactorRequired':
        setMessage(null)
        setStep({ kind: 'code' })
        break
      case 'TwoFactorSetupRequired':
        setMessage(null)
        if (result.twoFactorSetup) setStep({ kind: 'setup', ...result.twoFactorSetup })
        break
      case 'InvalidCode':
        setMessage('The code is wrong. Wait for the next one and try again.')
        break
      case 'TooManyAttempts':
        setMessage(`Too many attempts. Try again in ${Math.max(1, Math.ceil((result.retryAfterSeconds ?? 60) / 60))} min.`)
        break
      case 'Invalid':
        setMessage(step.kind === 'setup' ? 'The setup expired. Log in again.' : 'Wrong username or password.')
        if (step.kind !== 'password') setStep({ kind: 'password' })
        break
    }
  }

  // The pin input hands over the code it completed, before the state has it
  const submit = (event?: FormEvent, typed: string = code) => {
    event?.preventDefault()
    if (pending) return
    if (step.kind === 'setup') {
      if (typed.length === 6) completeSetup.mutate({ ticket: step.ticket, code: typed }, { onSuccess: handle })
      return
    }
    if (step.kind === 'code' && typed.length !== 6) return
    login.mutate({ username, password, code: step.kind === 'code' ? typed : undefined }, { onSuccess: handle })
  }

  const back = () => {
    setStep({ kind: 'password' })
    setCode('')
    setMessage(null)
  }

  if (step.kind === 'code')
    return (
      <AuthScreen title="One-time code" subtitle={<>Enter the code from your authenticator app for <b>{username}</b>.</>}>
        <form onSubmit={submit}>
          <Stack gap="sm">
            {error && <Alert color="red">{error}</Alert>}
            <PinInput length={6} type="number" oneTimeCode autoFocus value={code} onChange={setCode}
              onComplete={value => submit(undefined, value)} aria-label="One-time code" />
            <Group justify="space-between" mt="xs">
              <Button variant="subtle" color="gray" onClick={back}>Back</Button>
              <Button type="submit" size="sm" disabled={code.length !== 6} loading={pending}>Sign in</Button>
            </Group>
          </Stack>
        </form>
      </AuthScreen>
    )

  if (step.kind === 'setup')
    return (
      <AuthScreen title="Set up one-time codes"
        subtitle="This server requires a code from an authenticator app at every login. Scan the QR code or type the secret into the app, then enter the code it shows.">
        <form onSubmit={submit}>
          <Stack gap="sm">
            {error && <Alert color="red">{error}</Alert>}
            <Group align="flex-start" wrap="nowrap">
              <QrCode value={step.uri} />
              <Stack gap={4}>
                <Text size="xs" c="dimmed">Secret</Text>
                <Code>{step.secret.match(/.{1,4}/g)?.join(' ')}</Code>
              </Stack>
            </Group>
            <PinInput length={6} type="number" oneTimeCode value={code} onChange={setCode}
              onComplete={value => submit(undefined, value)} aria-label="One-time code" />
            <Group justify="space-between" mt="xs">
              <Button variant="subtle" color="gray" onClick={back}>Back</Button>
              <Button type="submit" size="sm" disabled={code.length !== 6} loading={pending}>Turn on and sign in</Button>
            </Group>
          </Stack>
        </form>
      </AuthScreen>
    )

  return (
    <AuthScreen title="Sign in" subtitle="Use a panel administrator account. Accounts of coordinator users do not work here.">
      <form onSubmit={submit}>
        <Stack gap="sm">
          {error && <Alert color="red">{error}</Alert>}
          <TextInput label="Username" autoComplete="username" autoFocus value={username}
            onChange={event => setUsername(event.currentTarget.value)} />
          <PasswordInput label="Password" autoComplete="current-password" value={password}
            onChange={event => setPassword(event.currentTarget.value)} />
          <Button type="submit" size="sm" mt="xs" disabled={!username.trim() || !password} loading={pending}>
            Sign in
          </Button>
          <Text size="xs" c="dimmed">
            Lost access? Run <Code>reset-panel-accounts --yes</Code> on the server and create a new administrator with
            the setup code from its log.
          </Text>
        </Stack>
      </form>
    </AuthScreen>
  )
}
