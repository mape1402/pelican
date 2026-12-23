"""Verify caller isolation and fail-closed selection before any public network subprocess."""
import importlib.util
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location('symbols', Path(__file__).parents[1] / 'verify_public_symbols.py')
symbols = importlib.util.module_from_spec(spec)
spec.loader.exec_module(symbols)


class PublicSymbolContextTests(unittest.TestCase):
    def test_missing_public_scope_or_stable_version_never_launches_a_child(self):
        for environment in ({}, {'PUBLIC_FEED_ONLY': 'false', 'PUBLIC_VERSION': '1.2.3'},
                            {'PUBLIC_FEED_ONLY': 'true', 'PUBLIC_VERSION': '1.2.3-preview'},
                            {'PUBLIC_FEED_ONLY': 'true', 'PUBLIC_VERSION': '01.2.3'}):
            with self.subTest(environment=environment), patch.dict(symbols.os.environ, environment, clear=True), patch.object(symbols.subprocess, 'run') as run:
                with self.assertRaises(ValueError): symbols.main()
                run.assert_not_called()

    def test_prior_receipt_is_preserved_and_not_reused(self):
        with tempfile.TemporaryDirectory() as temporary:
            receipt = Path(temporary) / 'public-symbols.json'
            receipt.write_text('prior immutable evidence')
            with patch.dict(symbols.os.environ, {'PUBLIC_FEED_ONLY': 'true', 'PUBLIC_VERSION': '1.2.3', 'DELIVERY_OUTPUT': temporary}, clear=True), patch.object(symbols.subprocess, 'run') as run:
                with self.assertRaises(ValueError): symbols.main()
                run.assert_not_called()
            self.assertEqual('prior immutable evidence', receipt.read_text())

    def test_publisher_and_source_credentials_are_not_given_to_public_children(self):
        environment = {'GH_TOKEN': 'synthetic', 'GITHUB_TOKEN': 'synthetic', 'NUGET_API_KEY': 'synthetic',
                       'ELISA_A2A_TOKEN': 'synthetic', 'NuGetPackageSourceCredentials_Private': 'synthetic',
                       'VSS_NUGET_EXTERNAL_FEED_ENDPOINTS': 'synthetic', 'NUGET_PLUGIN_PATHS': 'synthetic',
                       'PUBLIC_VERSION': '1.2.3', 'PATH': '/usr/bin'}
        self.assertEqual({'PUBLIC_VERSION': '1.2.3', 'PATH': '/usr/bin'}, symbols.public_environment(environment))
        self.assertIn('GH_TOKEN', environment)
