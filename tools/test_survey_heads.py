import struct
import unittest

from survey_heads import actor_links, companion


class HeadSurveyTests(unittest.TestCase):
    def test_extras_only(self):
        links, references = actor_links([
            ('child.xml', b'<Extras><reference filename="mid.xml" node="Extras"/></Extras>'),
            ('mid.xml', b'<Extras><reference filename="base.xml" node="Extras"/></Extras>'),
            ('Base.xml', b'<Extras><LSH>Example.lsh</LSH></Extras>'),
            ('other.xml', b'<Extras><reference filename="Base.xml" node="Other"/></Extras>'),
            ('voice.xml', b'<voice><line>sound.mms</line></voice>'),
            ('cycle.xml', b'<Extras><reference filename="cycle.xml" node="Extras"/></Extras>')])
        self.assertEqual(links['Base.xml']['included_by'], ['child.xml', 'mid.xml'])
        self.assertEqual(references, {'example.lsh', 'sound.mms'})

    def test_companion_framing(self):
        library = struct.pack('<4sI20xI', b'MMLF', 4, 1) + b'x'
        clip = struct.pack('<4s7I', b'MMSF', 3, 4, 100, 0, 0, 36, 0) + b'.wav'
        row = companion(clip + library * 2)
        self.assertEqual(row['library_versions'], [4, 4])
        self.assertTrue(row['has_wave'])
        self.assertEqual(companion(library)['library_versions'], [4])
        for data in (b'', clip, clip[:-1], library[:-1], library + b'x', b'MMSF'):
            with self.assertRaises(ValueError):
                companion(data)
