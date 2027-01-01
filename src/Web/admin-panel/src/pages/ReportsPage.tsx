import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Alert, Anchor, Badge, Button, Card, Group, Image, Stack, Text, Title } from '@mantine/core'
import { Link, useParams } from 'react-router'
import { deleteReportedMessage, getBans, getReports, reportImageUrl, setReportClosed, type Report } from '../api/client'
import { QueryState } from '../components/QueryState'
import { formatDateTime } from '../format'

const reasons: Record<Report['complaints'][number]['reason'], string> = {
  Spam: 'Spam or fraud',
  Abuse: 'Insults or harassment',
  Violence: 'Threats or violence',
  SexualContent: 'Sexual content',
  ChildHarm: 'Harm to children',
  Other: 'Other',
}

const nameOf = (user: Report['target'], id: number) => user?.username ?? `Deleted user #${id}`

const placeOf = ({ message }: Report) => {
  if (!message) return 'User reported'
  const chat = message.chatKind === 'Direct' ? 'Direct chat' : message.chatKind === 'Group' ? `Group ${message.chatName ?? ''}` : `#${message.chatName ?? ''}`
  return `${chat} · ${formatDateTime(message.sentAt)}`
}

export function ReportsPage() {
  const { id = '' } = useParams()
  const client = useQueryClient()
  const key = ['reports', id]
  const reports = useQuery({ queryKey: key, queryFn: () => getReports(id), refetchInterval: 15_000 })
  // Who is banned already is not offered a ban
  const bans = useQuery({ queryKey: ['bans', id], queryFn: () => getBans(id), refetchInterval: 30_000 })
  const [showsClosed, setShowsClosed] = useState(false)

  const refresh = () => client.invalidateQueries({ queryKey: key })
  const close = useMutation({
    mutationFn: (change: { reportId: number, isClosed: boolean }) => setReportClosed(id, change.reportId, change.isClosed),
    onSettled: refresh,
  })
  const remove = useMutation({ mutationFn: (reportId: number) => deleteReportedMessage(id, reportId), onSettled: refresh })
  const error = close.error ?? remove.error
  const busy = close.isPending || remove.isPending

  const card = (report: Report) => <ReportCard key={report.id} report={report} coordinatorId={id} busy={busy}
    isBanned={bans.data?.some(ban => ban.kind === 'Account' && ban.userId === report.targetUserId) ?? false}
    onClosed={isClosed => { remove.reset(); close.mutate({ reportId: report.id, isClosed }) }}
    onDelete={() => { close.reset(); remove.mutate(report.id) }} />

  return <Stack gap="lg">
    <Anchor component={Link} to={`/coordinators/${id}`}>← Coordinator</Anchor>
    <Title order={2}>Reports</Title>
    {error && <Alert color="red">{error.message}</Alert>}
    <QueryState query={reports}>{all => {
      const open = all.filter(report => !report.closedAt)
      const closed = all.filter(report => report.closedAt)
      return <Stack gap="md">
        {open.length === 0 && <Text c="dimmed">No open reports.</Text>}
        {open.map(card)}
        {closed.length > 0 && <Button variant="subtle" color="gray" style={{ alignSelf: 'flex-start' }} aria-expanded={showsClosed}
          onClick={() => setShowsClosed(value => !value)}>{showsClosed ? 'Hide' : 'Show'} closed · {closed.length}</Button>}
        {showsClosed && closed.map(card)}
      </Stack>
    }}</QueryState>
  </Stack>
}

function ReportCard({ report, coordinatorId, isBanned, busy, onClosed, onDelete }: {
  report: Report, coordinatorId: string, isBanned: boolean, busy: boolean, onClosed: (isClosed: boolean) => void, onDelete: () => void
}) {
  const { message } = report
  const isOpen = !report.closedAt
  const wrap = { whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' } as const
  return <Card withBorder padding="md"><Stack gap="sm">
    <Group justify="space-between" align="start">
      <div>
        <Text fw={600}>{nameOf(report.target, report.targetUserId)} <Text span size="sm" c="dimmed">#{report.targetUserId}</Text></Text>
        <Text size="sm" c="dimmed">{placeOf(report)}</Text>
      </div>
      <Group gap="xs">
        {message?.isDeleted && <Badge color="gray">Message deleted</Badge>}
        {isBanned && <Badge color="red">User banned</Badge>}
      </Group>
    </Group>

    {message && <Stack gap="xs" pl="sm" style={{ borderLeft: '3px solid var(--mantine-color-default-border)' }}>
      {message.files.map((file, index) => file.previewUrl
        ? <Image key={index} src={reportImageUrl(coordinatorId, file.previewUrl)} alt={file.fileName} radius="sm" fit="contain" mah={240} maw={360} w="auto" />
        : <Text key={index} size="sm" c="dimmed">{file.fileName}</Text>)}
      {message.text && <Text style={wrap}>{message.text}</Text>}
    </Stack>}

    {report.complaints.map(complaint => <div key={complaint.userId}>
      <Text size="sm" fw={600}>{reasons[complaint.reason]}</Text>
      {complaint.comment && <Text size="sm" style={wrap}>{complaint.comment}</Text>}
      <Text size="xs" c="dimmed">{nameOf(complaint.user, complaint.userId)} · {formatDateTime(complaint.createdAt)}</Text>
    </div>)}

    {report.closedAt && <Text size="sm" c="dimmed">Closed by {report.closedBy?.username ?? 'the control panel'} · {formatDateTime(report.closedAt)}</Text>}

    <Group gap="sm">
      {isOpen && message && !message.isDeleted && <Button size="xs" variant="default" disabled={busy} onClick={onDelete}>Delete message</Button>}
      {isOpen && report.target && !isBanned && <Button size="xs" variant="default" component={Link} to={`/coordinators/${coordinatorId}/bans?user=${report.targetUserId}`}>Ban…</Button>}
      <Button size="xs" variant={isOpen ? 'filled' : 'default'} disabled={busy} onClick={() => onClosed(isOpen)}>{isOpen ? 'Close' : 'Open again'}</Button>
    </Group>
  </Stack></Card>
}
