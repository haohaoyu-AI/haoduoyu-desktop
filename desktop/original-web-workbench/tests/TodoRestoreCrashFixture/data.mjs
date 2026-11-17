import {rows as backupRows} from '../LogicalBackupFixture/data.mjs';

// Reuse the existing made-up rows and one metadata record for five exact puts.
export const rows = {...backupRows, meta: [backupRows.meta[0]]};
