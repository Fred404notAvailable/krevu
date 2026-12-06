export const MAX_ATTACHMENTS_PER_PROMPT = 10;
export const MAX_ATTACHMENT_BYTES = 20 * 1024 * 1024;

export const ALLOWED_ATTACHMENT_EXTENSIONS = [
  '.txt', '.md', '.markdown', '.csv', '.tsv', '.json',
  '.pdf', '.docx', '.xlsx', '.pptx',
  '.png', '.jpg', '.jpeg', '.webp', '.gif',
] as const;

export const ALLOWED_ATTACHMENT_ACCEPT = ALLOWED_ATTACHMENT_EXTENSIONS.join(',');

export const CANNOT_VIEW_IMAGE_MESSAGE = 'an image is attached but this model cannot view it';

export function formatAttachmentSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

export function attachmentValidationProblem(file: { name: string; size: number }, currentCount: number): string | null {
  if (currentCount + 1 > MAX_ATTACHMENTS_PER_PROMPT) {
    return `You can attach at most ${MAX_ATTACHMENTS_PER_PROMPT} files per prompt.`;
  }
  if (file.size <= 0) {
    return `"${file.name}" is empty.`;
  }
  if (file.size > MAX_ATTACHMENT_BYTES) {
    return `"${file.name}" exceeds the 20 MB per-file limit.`;
  }
  const lower = file.name.toLowerCase();
  const ok = ALLOWED_ATTACHMENT_EXTENSIONS.some((ext) => lower.endsWith(ext));
  if (!ok) {
    return `"${file.name}" has an unsupported file type.`;
  }
  return null;
}
