import type {
  AnalysisStatus,
  CandidateAssessmentKind,
  CandidateSignal,
  InvestigationStatus,
  SuggestedAction,
} from '../../types/api'

/** Deterministic signals from the backend's candidate finder, not from the AI. */
export const signalLabels: Record<CandidateSignal, string> = {
  amount_equal: 'Same amount',
  amount_digits_transposed: 'Digits swapped (difference divides by 9)',
  reference_equal: 'Same reference',
  reference_similar: 'Similar reference',
  name_similar: 'Similar name',
  same_date: 'Same date',
}

/** The AI service may only suggest one of these; every one needs a person to act. */
export const actionLabels: Record<SuggestedAction, string> = {
  review_candidate_match: 'Review the candidate record as a possible match',
  prepare_correcting_entry_for_approval: 'Prepare a correcting entry for approval',
  prepare_bank_charge_adjustment_for_approval: 'Prepare a bank charge adjustment for approval',
  record_bank_initiated_entry_for_approval: 'Record the bank-initiated entry, for approval',
  move_to_suspense_and_identify_payer: 'Move to suspense and identify the payer',
  contact_bank: 'Contact the bank',
  no_action_timing_difference: 'No action: timing difference',
  investigate_further: 'Investigate further',
}

export const assessmentLabels: Record<CandidateAssessmentKind, { text: string; tone: string }> = {
  likely_same_transaction: { text: 'Likely the same transaction', tone: 'bg-teal-50 text-teal-800' },
  possible: { text: 'Possible', tone: 'bg-amber-50 text-amber-800' },
  unlikely: { text: 'Unlikely', tone: 'bg-slate-100 text-slate-600' },
}

export const analysisStatusLabels: Record<AnalysisStatus, { text: string; tone: string }> = {
  analysis_completed: { text: 'Analysis completed', tone: 'bg-teal-50 text-teal-800' },
  insufficient_evidence: { text: 'Not enough evidence to explain it', tone: 'bg-amber-50 text-amber-800' },
  refused: { text: 'The model declined', tone: 'bg-red-50 text-red-700' },
  invalid_output: { text: 'The model gave an unusable answer; nothing is shown. Try again.', tone: 'bg-red-50 text-red-700' },
}

export const investigationStatusClass: Record<InvestigationStatus, string> = {
  Open: 'bg-sky-100 text-sky-800',
  Investigating: 'bg-amber-100 text-amber-800',
  Resolved: 'bg-emerald-100 text-emerald-800',
}

export const partLabels: Record<string, string> = {
  summary: 'Summary',
  finding: 'Finding',
  candidate_assessment: 'Candidate assessment',
  conflict: 'Conflict',
  limitation: 'Limitation',
  action_reason: 'Action reason',
}
