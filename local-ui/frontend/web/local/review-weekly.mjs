import {weeklyReviews} from '../pages/review-weekly.mjs';
import {readReviewCollection} from '../review-controller.mjs';

export async function readLocalWeeklyReports(read, account, current) {
  const collection = await readReviewCollection(read, 'reports', account, current);
  return collection && weeklyReviews(collection.items, account);
}
