import importlib.util
import json
import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location('blog', ROOT / 'scripts/generate-blog.py')
blog = importlib.util.module_from_spec(spec)
spec.loader.exec_module(blog)


class BlogTests(unittest.TestCase):
    def test_image_dimensions_caption_and_escaping(self):
        result = blog.paragraph_html('![Chat & tools](/media/chat-agent/chat-result.webp){1550x1440}\nAn example <session>.')
        self.assertIn('width="1550" height="1440"', result)
        self.assertIn('loading="lazy"', result)
        self.assertIn('Chat &amp; tools', result)
        self.assertIn('An example &lt;session&gt;.', result)

    def test_missing_image_fails(self):
        with self.assertRaises(ValueError):
            blog.paragraph_html('![Missing](/media/missing.webp){100x100}')

    def test_schema_is_valid_json_for_special_characters(self):
        result = blog.page_head('A "quote" & a <tag>', 'A "description"', 'https://getomnikey.com/blog/test', published='2026-12-08')
        schema = json.loads(re.search(r'application/ld\+json">\s*(.*?)\s*</script>', result, re.S).group(1))
        self.assertEqual(schema['headline'], 'A "quote" & a <tag>')
        self.assertEqual(schema['datePublished'], '2026-12-08')
        self.assertIn('author', schema)


if __name__ == '__main__':
    unittest.main()
