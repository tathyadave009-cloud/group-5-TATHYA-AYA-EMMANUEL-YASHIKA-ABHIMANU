
import {
  useCallback,
  useEffect,
  useState,
  useRef,
  type FormEvent
} from 'react'
import { isManager } from './auth'

const departments = [
  'TRANSIT',
  'UTIL',
  'RES',
  'SEC',
  'FIN',
  'HR',
  'EMS'
]

const revenueSources = [
  'FINES',
  'FARES',
  'BILLS',
  'FEES'
] as const

type RevenueSource = typeof revenueSources[number]

type Revenue = {
  id: string
  source: string
  departmentCode: string
  amount: number
  description: string
  createdAtUtc: string
  residentId?: string | null
  dueDate?: string | null
  overdueNoticeStatus?: string | null
}

type RevenueResult = {
  approved: boolean
  message: string
  revenue: Revenue | null
}

type RevenueSummary = Record<RevenueSource, number>

type NoticeResult = {
  fineId: string
  status: string
}

const API_URL = '/api/budget/v1/revenue'

const formatCAD = (amount: number) =>
  new Intl.NumberFormat('en-CA', {
    style: 'currency',
    currency: 'CAD'
  }).format(amount)

// Read the standard API error message.
async function readError(
  response: Response,
  fallback: string
): Promise<string> {
  const body = await response.json().catch(() => null)

  return typeof body?.message === 'string'
    ? body.message
    : fallback
}

// Match the backend's UTC overdue date comparison.
function isOverdue(revenue: Revenue): boolean {
  const today = new Date().toISOString().slice(0, 10)

  return Boolean(
    revenue.dueDate &&
    revenue.dueDate < today
  )
}

function RevenueSection() {
  const [source, setSource] =
    useState<RevenueSource>('FINES')

  const [departmentCode, setDepartmentCode] =
    useState('SEC')

  const [amount, setAmount] = useState('')
  const [description, setDescription] = useState('')
  const [residentId, setResidentId] = useState('')
  const [dueDate, setDueDate] = useState('')

  const [loading, setLoading] = useState(false)
  const [error, setError] = useState('')

  const [result, setResult] =
    useState<RevenueResult | null>(null)

  const [summary, setSummary] =
    useState<RevenueSummary>({
      FINES: 0,
      FARES: 0,
      BILLS: 0,
      FEES: 0
    })

  const [summaryError, setSummaryError] =
    useState('')

  // BF-20: Individual revenue records and notice state.
  const [revenues, setRevenues] =
    useState<Revenue[]>([])

  const [revenuesLoaded, setRevenuesLoaded] =
    useState(false)

  const [revenuesError, setRevenuesError] =
    useState('')

  const [noticeBusyId, setNoticeBusyId] =
    useState<string | null>(null)

  const [noticeMessage, setNoticeMessage] =
    useState('')

  const [noticeError, setNoticeError] =
    useState('')

  // BF-25: Only Managers can perform write actions.
  const canManage = isManager()
  const revenueRequestId = useRef(0)

  const loadSummary = useCallback(async () => {
    try {
      const response = await fetch(
        `${API_URL}/summary`
      )

      if (!response.ok) {
        throw new Error(
          'Unable to load revenue totals.'
        )
      }

      const data: RevenueSummary =
        await response.json()

      setSummary(data)
      setSummaryError('')
    } catch {
      setSummaryError(
        'Unable to retrieve revenue totals.'
      )
    }
  }, [])

    // BF-20: Retrieve individual revenue records.
  const loadRevenues = useCallback(async () => {
    const requestId = ++revenueRequestId.current

    try {
      const response = await fetch(API_URL)

      if (requestId !== revenueRequestId.current) return

      if (!response.ok) {
        const message = await readError(
          response,
          'Unable to load revenue records.'
        )

        if (requestId !== revenueRequestId.current) return

        setRevenuesError(message)
        return
      }

      const data: Revenue[] = await response.json()

      if (requestId !== revenueRequestId.current) return

      if (!Array.isArray(data)) {
        throw new Error('Unexpected revenue response.')
      }

      setRevenues(data)
      setRevenuesLoaded(true)
      setRevenuesError('')
    } catch {
      if (requestId !== revenueRequestId.current) return

      setRevenuesError(
        'Unable to retrieve revenue records.'
      )
    }
  }, [])
  useEffect(() => {
    void loadSummary()
    void loadRevenues()

    const interval = window.setInterval(() => {
      void loadSummary()
      void loadRevenues()
    }, 3000)

    return () => window.clearInterval(interval)
  }, [loadSummary, loadRevenues])

  async function handleSubmit(
    event: FormEvent<HTMLFormElement>
  ) {
    event.preventDefault()

    if (!canManage) {
      setError('Only Managers can record revenue.')
      return
    }

    const revenueAmount = Number(amount)

    if (
      amount.trim() === '' ||
      !Number.isFinite(revenueAmount) ||
      revenueAmount <= 0 ||
      !/^\d+(\.\d{1,2})?$/.test(amount.trim())
    ) {
      setError(
        'Enter a valid amount with at most two decimal places.'
      )
      setResult(null)
      return
    }

    if (!description.trim()) {
      setError('Description is required.')
      setResult(null)
      return
    }

    if (
      source === 'FINES' &&
      Boolean(residentId.trim()) !== Boolean(dueDate)
    ) {
      setError(
        'Provide both Resident ID and due date, or leave both empty.'
      )
      setResult(null)
      return
    }

    setLoading(true)
    setError('')
    setResult(null)

    try {
      const response = await fetch(API_URL, {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json'
        },
        body: JSON.stringify({
          source,
          departmentCode,
          amount: revenueAmount,
          description: description.trim(),
          residentId:
            source === 'FINES'
              ? residentId.trim() || null
              : null,
          dueDate:
            source === 'FINES'
              ? dueDate || null
              : null
        })
      })

      if (!response.ok) {
        setError(
          await readError(
            response,
            'Revenue request failed.'
          )
        )
        return
      }

      const data: RevenueResult =
        await response.json()

      setResult(data)

      if (data.approved) {
        setAmount('')
        setDescription('')
        setResidentId('')
        setDueDate('')

        await Promise.all([
          loadSummary(),
          loadRevenues()
        ])
      }
    } catch {
      setError(
        'Unable to connect to the revenue API.'
      )
    } finally {
      setLoading(false)
    }
  }

  // BF-20: Send an overdue fine notice to Security.
  async function sendOverdueNotice(revenue: Revenue) {
    if (
      !canManage ||
      noticeBusyId !== null ||
      revenue.source !== 'FINES' ||
      !revenue.residentId?.trim() ||
      !isOverdue(revenue) ||
      revenue.overdueNoticeStatus === 'Sent'
    ) {
      return
    }

    setNoticeBusyId(revenue.id)
    setNoticeMessage('')
    setNoticeError('')

    try {
      const response = await fetch(
        `${API_URL}/${encodeURIComponent(revenue.id)}/overdue-notice`,
        {
          method: 'POST'
        }
      )

      if (!response.ok) {
        setNoticeError(
          await readError(
            response,
            `Unable to send notice (HTTP ${response.status}).`
          )
        )

        await loadRevenues()
        return
      }

 const data: NoticeResult =
        await response.json()

      // Ignore revenue requests started before the notice update.
      revenueRequestId.current++

      setRevenues((current) =>
        current.map((item) =>
          item.id === revenue.id
            ? {
                ...item,
                overdueNoticeStatus: data.status
              }
            : item
        )
      )

      if (data.status === 'Sent') {
        setNoticeMessage(
          'Overdue notice successfully sent to Security.'
        )
      } else if (data.status === 'Failed') {
        setNoticeError(
          'Security notification failed. You can retry the notice.'
        )
      } else {
        setNoticeError(
          'Unexpected notification status returned by the API.'
        )
      }

      await loadRevenues()
    } catch {
      setNoticeError(
        'Unable to connect to the notification API.'
      )
    } finally {
      setNoticeBusyId(null)
    }
  }

  const grandTotal = revenueSources.reduce(
    (total, currentSource) =>
      total + summary[currentSource],
    0
  )

  return (
    <section aria-labelledby="revenue-heading">
      <h2 id="revenue-heading">
        BF-15 — Revenue Management
      </h2>

      {canManage ? (
        <>
          <h3>Record City Revenue</h3>

          <form onSubmit={handleSubmit}>
            <div>
              <label htmlFor="revenue-source">
                Revenue Source
              </label>

              <select
                id="revenue-source"
                value={source}
                onChange={(event) => {
                  setSource(
                    event.target.value as RevenueSource
                  )
                  setResidentId('')
                  setDueDate('')
                }}
              >
                {revenueSources.map((item) => (
                  <option key={item} value={item}>
                    {item}
                  </option>
                ))}
              </select>
            </div>

            <div>
              <label htmlFor="revenue-department">
                Department
              </label>

              <select
                id="revenue-department"
                value={departmentCode}
                onChange={(event) =>
                  setDepartmentCode(event.target.value)
                }
              >
                {departments.map((department) => (
                  <option
                    key={department}
                    value={department}
                  >
                    {department}
                  </option>
                ))}
              </select>
            </div>

            <div>
              <label htmlFor="revenue-amount">
                Amount (CAD)
              </label>

              <input
                id="revenue-amount"
                type="number"
                min="0.01"
                step="0.01"
                required
                value={amount}
                onChange={(event) =>
                  setAmount(event.target.value)
                }
              />
            </div>

            <div>
              <label htmlFor="revenue-description">
                Description
              </label>

              <input
                id="revenue-description"
                type="text"
                required
                value={description}
                onChange={(event) =>
                  setDescription(event.target.value)
                }
              />
            </div>

            {source === 'FINES' && (
              <>
                <div>
                  <label htmlFor="fine-resident-id">
                    Resident ID
                  </label>

                  <input
                    id="fine-resident-id"
                    type="text"
                    value={residentId}
                    onChange={(event) =>
                      setResidentId(event.target.value)
                    }
                  />
                </div>

                <div>
                  <label htmlFor="fine-due-date">
                    Fine Due Date
                  </label>

                  <input
                    id="fine-due-date"
                    type="date"
                    value={dueDate}
                    onChange={(event) =>
                      setDueDate(event.target.value)
                    }
                  />
                </div>

                <p>
                  Resident ID and due date are required
                  to send an overdue notice to Security.
                </p>
              </>
            )}

            <button type="submit" disabled={loading}>
              {loading
                ? 'Recording...'
                : 'Record Revenue'}
            </button>
          </form>
        </>
      ) : (
        <p>Revenue management is read-only for your role.</p>
      )}

      {error && <p role="alert">Error: {error}</p>}

      {result && (
        <section aria-live="polite">
          <h3>
            {result.approved
              ? 'Revenue Recorded Successfully'
              : 'Revenue Rejected'}
          </h3>
          <p>{result.message}</p>
        </section>
      )}

      <section>
        <h3>Revenue Totals</h3>
        <p>Automatically updates every 3 seconds.</p>

        {summaryError && (
          <p role="alert">{summaryError}</p>
        )}

        <table>
          <thead>
            <tr>
              <th>Revenue Source</th>
              <th>Total (CAD)</th>
            </tr>
          </thead>

          <tbody>
            {revenueSources.map((item) => (
              <tr key={item}>
                <td>{item}</td>
                <td>{formatCAD(summary[item])}</td>
              </tr>
            ))}

            <tr>
              <th scope="row">Grand Total</th>
              <td>{formatCAD(grandTotal)}</td>
            </tr>
          </tbody>
        </table>
      </section>

      <section>
        <h3>Recorded Revenue — BF-20</h3>
        <p>Automatically updates every 3 seconds.</p>

        {revenuesError && (
          <p role="alert">{revenuesError}</p>
        )}

        {noticeError && (
          <p role="alert" style={{ color: 'crimson' }}>
            {noticeError}
          </p>
        )}

        {noticeMessage && (
          <p role="status" style={{ color: 'green' }}>
            {noticeMessage}
          </p>
        )}

        {!revenuesLoaded && !revenuesError && (
          <p>Loading revenue records...</p>
        )}

        {revenuesLoaded && revenues.length === 0 && (
          <p>No revenue records yet.</p>
        )}

        {revenues.length > 0 && (
          <div style={{ overflowX: 'auto' }}>
            <table>
              <thead>
                <tr>
                  <th>Source</th>
                  <th>Department</th>
                  <th>Amount</th>
                  <th>Description</th>
                  <th>Resident ID</th>
                  <th>Due Date</th>
                  <th>Recorded Date</th>
                  <th>Notice Status</th>
                  {canManage && <th>Action</th>}
                </tr>
              </thead>

              <tbody>
                {revenues.map((revenue) => {
                  const isFine =
                    revenue.source === 'FINES'

                  const hasDetails = Boolean(
                    revenue.residentId?.trim() &&
                    revenue.dueDate
                  )

                  const sent =
                    revenue.overdueNoticeStatus === 'Sent'

                  const failed =
                    revenue.overdueNoticeStatus === 'Failed'

                  const eligible =
                    isFine &&
                    hasDetails &&
                    isOverdue(revenue) &&
                    !sent

                  return (
                    <tr key={revenue.id}>
                      <td>{revenue.source}</td>
                      <td>{revenue.departmentCode}</td>
                      <td>{formatCAD(revenue.amount)}</td>
                      <td>{revenue.description}</td>
                      <td>{revenue.residentId || '—'}</td>
                      <td>{revenue.dueDate || '—'}</td>

                      <td>
                        {new Date(
                          revenue.createdAtUtc
                        ).toLocaleString()}
                      </td>

                      <td>
                        {!isFine ? (
                          '—'
                        ) : (
                          <span
                            style={{
                              color: sent
                                ? 'green'
                                : failed
                                  ? 'crimson'
                                  : undefined,
                              fontWeight: 600
                            }}
                          >
                            {revenue.overdueNoticeStatus ||
                              'Not sent'}
                          </span>
                        )}
                      </td>

                      {canManage && (
                        <td>
                          {!isFine ? (
                            '—'
                          ) : sent ? (
                            'Already sent'
                          ) : !hasDetails ? (
                            'Missing fine details'
                          ) : !isOverdue(revenue) ? (
                            'Not overdue'
                          ) : (
                            <button
                              type="button"
                              disabled={
                                !eligible ||
                                noticeBusyId !== null
                              }
                              onClick={() =>
                                void sendOverdueNotice(
                                  revenue
                                )
                              }
                            >
                              {noticeBusyId === revenue.id
                                ? 'Sending...'
                                : failed
                                  ? 'Retry notice'
                                  : 'Send overdue notice'}
                            </button>
                          )}
                        </td>
                      )}
                    </tr>
                  )
                })}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </section>
  )
}

export default RevenueSection
