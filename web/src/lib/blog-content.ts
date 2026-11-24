import { readdir, readFile } from 'node:fs/promises';
import path from 'node:path';
import { resolveContentDir } from './content';
import {
  BlogCategories,
  parsePost,
  sortPosts,
  validatePosts,
  type BlogCategory,
  type Post,
} from './blog';

export interface BlogData {
  categories: BlogCategory[];
  /** Published posts (no drafts), newest first. */
  posts: Post[];
}

/** Reads content/blog/categories.json and content/blog/*.md. Throws on invalid content (fails loudly). */
export async function loadBlog(): Promise<BlogData> {
  const dir = path.join(resolveContentDir(), 'blog');
  const categories = BlogCategories.parse(
    JSON.parse(await readFile(path.join(dir, 'categories.json'), 'utf8')),
  );
  const files = (await readdir(dir)).filter((f) => f.endsWith('.md')).sort();
  const posts = await Promise.all(
    files.map(async (f) => parsePost(f, await readFile(path.join(dir, f), 'utf8'))),
  );
  return { categories, posts: sortPosts(validatePosts(posts, categories)) };
}
