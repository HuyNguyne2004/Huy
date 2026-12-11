/**
 * Tiện ích xử lý tên tệp và giải quyết xung đột tên trùng
 */

export interface SplitFileNameResult {
  baseName: string;
  extension: string;
}

/**
 * Tách tên tệp thành phần tên gốc và đuôi mở rộng
 * Ví dụ: "bao_cao.docx" -> { baseName: "bao_cao", extension: ".docx" }
 *        ".gitignore" -> { baseName: ".gitignore", extension: "" }
 *        "archive.tar.gz" -> { baseName: "archive.tar", extension: ".gz" }
 */
export function splitFileName(fileName: string): SplitFileNameResult {
  if (!fileName) return { baseName: '', extension: '' };
  
  const lastDotIndex = fileName.lastIndexOf('.');
  if (lastDotIndex <= 0) {
    // Không có dấu chấm hoặc dấu chấm ở đầu (file ẩn unix)
    return { baseName: fileName, extension: '' };
  }
  
  return {
    baseName: fileName.substring(0, lastDotIndex),
    extension: fileName.substring(lastDotIndex),
  };
}

/**
 * Tự động tạo tên tệp không trùng lặp theo chuẩn Google Drive / Windows:
 * "bao_cao.docx" -> "bao_cao (1).docx", "bao_cao (2).docx"...
 */
export function generateUniqueFileName(fileName: string, existingNames: string[]): string {
  if (!existingNames || existingNames.length === 0) return fileName;

  const existingLowerSet = new Set(existingNames.map((n) => n.trim().toLowerCase()));
  if (!existingLowerSet.has(fileName.trim().toLowerCase())) {
    return fileName;
  }

  const { baseName, extension } = splitFileName(fileName);
  
  // Kiểm tra xem tên gốc đã có hậu tố "(N)" ở cuối chưa (ví dụ: "bao_cao (1)")
  const suffixRegex = /^(.*?)\s*\((\d+)\)$/;
  const match = baseName.match(suffixRegex);

  let cleanBaseName = baseName;
  let startCounter = 1;

  if (match) {
    cleanBaseName = match[1].trim();
    startCounter = parseInt(match[2], 10) + 1;
  }

  let counter = startCounter;
  let candidateName = `${cleanBaseName} (${counter})${extension}`;

  while (existingLowerSet.has(candidateName.toLowerCase())) {
    counter++;
    candidateName = `${cleanBaseName} (${counter})${extension}`;
  }

  return candidateName;
}

/**
 * Kiểm tra xem tệp mới có bị trùng tên với tệp nào trong danh sách hiện tại không
 */
export function checkFileNameConflict<T extends { name: string }>(
  newFileName: string,
  existingItems: T[]
): { hasConflict: boolean; conflictingItem?: T } {
  if (!existingItems || existingItems.length === 0 || !newFileName) {
    return { hasConflict: false };
  }

  const normalizedNewName = newFileName.trim().toLowerCase();
  const found = existingItems.find(
    (item) => item.name && item.name.trim().toLowerCase() === normalizedNewName
  );

  return {
    hasConflict: !!found,
    conflictingItem: found,
  };
}

/**
 * Định dạng kích thước tệp thân thiện
 */
export function formatFriendlyFileSize(bytes?: number): string {
  if (bytes === undefined || bytes === null || isNaN(bytes)) return '0 B';
  if (bytes === 0) return '0 B';
  const k = 1024;
  const sizes = ['B', 'KB', 'MB', 'GB', 'TB'];
  const i = Math.floor(Math.log(bytes) / Math.log(k));
  return `${parseFloat((bytes / Math.pow(k, i)).toFixed(1))} ${sizes[i]}`;
}
